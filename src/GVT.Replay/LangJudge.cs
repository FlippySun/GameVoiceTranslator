using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;

/// <summary>用 lang-probe 的结果检验“两种读法选哪个”：自动判断成中文的句子，按新规则会改用英文的有哪些。</summary>
static class LangJudge
{
    public static async Task<int> RunAsync(AppConfig cfg, string key, string tsv)
    {
        var tr = new QwenTranslator(cfg.DashScope, key, Glossary.Load(cfg.ResolveGlossaryPath()));
        var rows = File.ReadAllLines(tsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 4).ToList();
        var sem = new SemaphoreSlim(8);
        var results = await Task.WhenAll(rows.Select(async c =>
        {
            await sem.WaitAsync();
            try
            {
                var d = await TranslationChannel.ResolveReceiveLanguageAsync(c[2], c[1], c[3], tr, CancellationToken.None);
                return (Clip: c[0], Lang: c[1], Zh: c[2], En: c[3], Pick: d.Text, How: d.How);
            }
            finally { sem.Release(); }
        }));
        foreach (var g in results.GroupBy(r => r.How).OrderBy(g => g.Key))
        {
            Console.WriteLine($"\n== {g.Key}：{g.Count()}");
            if (g.Key == "auto-en") continue;
            foreach (var r in g) Console.WriteLine($"  [{r.Lang}] {r.Zh}  ⇒  {r.En}   → 用：{r.Pick}");
        }
        return 0;
    }
}
