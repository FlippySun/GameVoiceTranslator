using System.Diagnostics;
using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Maintenance;
using GVT.Core.Quality;

/// <summary>
/// regress：用固定语料跑一遍翻译，和基线比较误译率和延迟，变差就返回 1。
/// 只用内置术语包和仓库里的社区包（不读本机“我的术语”），保证不同电脑上跑的结果可以比较。
/// </summary>
static class Regress
{
    public sealed record Options(
        string CorpusDir,
        string BaselinePath,
        string ResultsDir,
        int Runs,
        int Parallel,
        string Env,
        bool UpdateBaseline,
        string? OnlyPack,
        int Limit);

    public static async Task<int> RunAsync(AppConfig cfg, string key, Options o)
    {
        var cases = Regression.LoadDirectory(o.CorpusDir, TermStore.DefaultPackId);
        if (o.OnlyPack != null) cases = cases.Where(c => c.Pack == o.OnlyPack).ToList();
        if (o.Limit > 0) cases = cases.Take(o.Limit).ToList();
        if (cases.Count == 0) { Console.Error.WriteLine($"{o.CorpusDir} 里没有语料"); return 2; }

        // 每个术语包一套翻译服务；只用内置包和仓库里的社区包，不读本机的“我的术语”
        var emptyDir = Path.Combine(Path.GetTempPath(), "gvt-regress-empty");
        Directory.CreateDirectory(emptyDir);
        var imported = Path.Combine(emptyDir, "packs");
        if (Directory.Exists(imported)) Directory.Delete(imported, true);
        var store = new TermStore(emptyDir);
        // 语料用到、内置里没有的包，从 community/packs 读仓库里的最新内容
        var community = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.CorpusDir).TrimEnd(Path.DirectorySeparatorChar))!, "community", "packs");
        foreach (var id in cases.Select(c => c.Pack).Distinct().Where(p => store.Find(p) == null))
            if (File.Exists(Path.Combine(community, id + ".json"))) store.Import(Path.Combine(community, id + ".json"));
        var translators = cases.Select(c => c.Pack).Distinct().ToDictionary(p => p, p =>
        {
            if (store.Find(p) == null) throw new InvalidOperationException($"语料用到的术语包 {p} 不存在");
            return new QwenTranslator(cfg.DashScope, key, store.Build(p, ""));
        });
        var fingerprint = translators.Values.First().PromptFingerprint();
        // 英译中先走和软件里一样的短报点快查（报点表、整句术语；不用本机快取），查到就不调用模型
        var quick = cases.Select(c => c.Pack).Distinct().ToDictionary(p => p, p => new GVT.Core.Pipeline.QuickTranslations(store.Build(p, ""), null));

        Console.WriteLine($"回归测试：{cases.Count} 句 × {o.Runs} 次，{cfg.DashScope.Translator} {Model(cfg)}，提示词指纹 {fingerprint}，并发 {o.Parallel}");
        var results = new CaseResult[cases.Count];
        using var gate = new SemaphoreSlim(o.Parallel);
        int done = 0;
        var tasks = cases.Select(async (c, i) =>
        {
            var r = new CaseResult { Id = c.Id, Direction = c.Direction, Pack = c.Pack, Section = c.Section, Source = c.Source, Manual = c.Manual };
            if (c.Direction == "en2zh" && quick[c.Pack].TryLookup(c.Source, out var q, out var how))
            {
                r.Quick = how;
                for (int run = 0; run < o.Runs; run++)
                {
                    r.Translations.Add(q);
                    r.Ms.Add(0);
                    r.Missing.Add(c.Manual ? Array.Empty<string>() : Regression.Missing(q, c.Must));
                }
            }
            for (int run = r.Runs; run < o.Runs; run++)
            {
                await gate.WaitAsync();
                Stopwatch sw = new();
                string tr = "";
                try
                {
                    // 网络出错（超时、断线）不是翻译质量问题：重试一次，计时只算成功的那次
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        sw = Stopwatch.StartNew();
                        try
                        {
                            var res = await translators[c.Pack].TranslateAsync(c.Source, Regression.ToDirection(c.Direction), Array.Empty<string>(), CancellationToken.None);
                            tr = res.Confidence == TranslationConfidence.High ? res.Text : $"[{res.Confidence}] {res.Text}";
                            break;
                        }
                        catch (Exception ex) { tr = "<错误> " + ex.Message; }
                    }
                }
                finally { gate.Release(); }
                sw.Stop();
                r.Translations.Add(tr);
                r.Ms.Add(Math.Round(sw.Elapsed.TotalMilliseconds));
                r.Missing.Add(c.Manual ? Array.Empty<string>() : Regression.Missing(tr, c.Must));
            }
            results[i] = r;
            var n = Interlocked.Increment(ref done);
            Console.WriteLine($"{(r.Manual ? "?" : r.Pass ? "✓" : r.Unstable ? "~" : "✗")} {n,3}/{cases.Count} {(r.Quick != "" ? "快查 " + r.Quick : $"{r.Ms.Average(),5:F0}ms")}  {c.Source}  →  {r.Translations[0]}"
                + (r.Missing.FirstOrDefault(m => m.Length > 0) is { } miss ? "   缺少: " + string.Join(", ", miss) : "")
                + (c.Reference != null && c.Manual ? "   参考：" + c.Reference : ""));
        });
        await Task.WhenAll(tasks);

        var report = new RegressionReport
        {
            Date = DateTime.Now,
            Env = o.Env,
            Translator = cfg.DashScope.Translator.ToString(),
            Model = Model(cfg),
            Fingerprint = fingerprint,
            AppVersion = UpdateChecker.CurrentVersion.ToString(3),
            Cases = results.ToList(),
        };
        report.Summary = Regression.Summarize(report.Cases);

        Directory.CreateDirectory(o.ResultsDir);
        var resultPath = Path.Combine(o.ResultsDir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{o.Env}-{report.Model}-{fingerprint}.json");
        File.WriteAllText(resultPath, report.ToJson(), new UTF8Encoding(false));
        Console.WriteLine();
        Console.WriteLine($"误译率 {report.Summary.FailRate:P1}（{report.Summary.FailedRuns}/{report.Summary.Runs} 次），不稳定 {report.Summary.Unstable} 句，" +
                          $"延迟 P50 {report.Summary.P50Ms:F0} ms / P95 {report.Summary.P95Ms:F0} ms。结果：{resultPath}");

        if (!File.Exists(o.BaselinePath))
        {
            if (!o.UpdateBaseline) { Console.WriteLine($"还没有基线（{o.BaselinePath}）。确认结果没问题后加 --update-baseline 保存。"); return 0; }
            File.WriteAllText(o.BaselinePath, report.ToJson(), new UTF8Encoding(false));
            Console.WriteLine($"已保存为基线：{o.BaselinePath}");
            return 0;
        }

        var baseline = RegressionReport.FromJson(File.ReadAllText(o.BaselinePath));
        var diff = Regression.Compare(baseline, report);
        var md = Regression.ToMarkdown(baseline, report, diff);
        Console.WriteLine();
        Console.WriteLine(md);
        File.WriteAllText(Path.ChangeExtension(resultPath, ".md"), md, new UTF8Encoding(false));
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            File.AppendAllText(summary, md);

        if (o.UpdateBaseline)
        {
            File.WriteAllText(o.BaselinePath, report.ToJson(), new UTF8Encoding(false));
            Console.WriteLine($"已更新基线：{o.BaselinePath}");
            return 0;
        }
        return diff.Regressed ? 1 : 0;
    }

    private static string Model(AppConfig cfg)
        => cfg.DashScope.Translator == TranslatorKind.Mt ? cfg.DashScope.MtModel : cfg.DashScope.LlmModel;
}
