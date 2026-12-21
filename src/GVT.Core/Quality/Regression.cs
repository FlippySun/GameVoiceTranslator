using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GVT.Core.Config;

namespace GVT.Core.Quality;

/// <summary>
/// 翻译回归测试：固定语料 + 关键词检查 + 和基线比较。这里只放不联网的部分（解析、判分、比较），
/// 真正调用翻译模型的在 GVT.Replay 的 regress 命令里。
/// </summary>
/// <remarks>
/// 语料格式（每行）：原文 ⇥ 必含关键词 ⇥ 参考译文（可省略）⇥ 额外标签（逗号分隔，可省略）
/// - 关键词：| 分隔“都要有”，/ 分隔“任选其一”，! 开头表示“不能出现”
/// - 以 # 开头的行是注释；紧跟在空行或文件开头之后的“# 标题”同时是下面几句的分组（标签）
/// </remarks>
public sealed record CorpusCase(string Direction, string Pack, string Section, string Source, string[] Must, string? Reference, string[] Tags)
{
    /// <summary>稳定的编号：方向 + 术语包 + 原文，改顺序、加句子都不影响已有句子的编号。</summary>
    public string Id => Regression.ShortHash($"{Direction}|{Pack}|{Source}");

    /// <summary>没有关键词、只有参考译文的句子只给人看，不判对错。</summary>
    public bool Manual => Must.Length == 0;
}

public sealed class CaseResult
{
    public string Id { get; set; } = "";
    public string Direction { get; set; } = "";
    public string Pack { get; set; } = "";
    public string Section { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> Translations { get; set; } = new();
    /// <summary>每次运行缺了哪些关键词（空数组 = 这次通过）。</summary>
    public List<string[]> Missing { get; set; } = new();
    public List<double> Ms { get; set; } = new();
    public bool Manual { get; set; }
    /// <summary>英译中短句走了快查（callout / term），没调用翻译模型。</summary>
    public string Quick { get; set; } = "";

    public int Runs => Translations.Count;
    public int FailedRuns => Missing.Count(m => m.Length > 0);
    /// <summary>每次都通过。</summary>
    public bool Pass => !Manual && FailedRuns == 0;
    /// <summary>每次都没通过。</summary>
    public bool Fail => !Manual && Runs > 0 && FailedRuns == Runs;
    /// <summary>有时通过有时不通过。</summary>
    public bool Unstable => !Manual && FailedRuns > 0 && FailedRuns < Runs;
}

public sealed class RegressionSummary
{
    public int Cases { get; set; }
    public int Runs { get; set; }
    public int FailedRuns { get; set; }
    /// <summary>失败次数 / 总次数（不含人工核对的句子）。</summary>
    public double FailRate { get; set; }
    public int Unstable { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public Dictionary<string, double> FailRateBySection { get; set; } = new();
}

public sealed class RegressionReport
{
    public DateTime Date { get; set; }
    /// <summary>在哪跑的（local / ci）。不同环境的网络差别大，只有同一环境才比较延迟。</summary>
    public string Env { get; set; } = "local";
    public string Translator { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>提示词指纹：提示词模板和模型参数的哈希，一眼看出跑的是哪一版提示词。</summary>
    public string Fingerprint { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public RegressionSummary Summary { get; set; } = new();
    public List<CaseResult> Cases { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static RegressionReport FromJson(string json) => JsonSerializer.Deserialize<RegressionReport>(json, Json) ?? new RegressionReport();
}

/// <summary>判定“变差了”的门槛。</summary>
public sealed record RegressionThresholds(double MaxFailRateIncrease = 0.02, double MaxP50Increase = 0.20);

public sealed class RegressionDiff
{
    /// <summary>基线里每次都通过、现在每次都没通过。</summary>
    public List<(CaseResult Before, CaseResult Now)> Broken { get; } = new();
    /// <summary>基线里每次都没通过、现在每次都通过。</summary>
    public List<(CaseResult Before, CaseResult Now)> Fixed { get; } = new();
    /// <summary>现在有时通过有时不通过（不算变差，但要提醒）。</summary>
    public List<CaseResult> Unstable { get; } = new();
    /// <summary>基线里没有的新句子。</summary>
    public List<CaseResult> Added { get; } = new();
    public double FailRateDelta { get; set; }
    /// <summary>现在的 P50 / 基线的 P50；环境不同时为 null（不比较延迟）。</summary>
    public double? P50Ratio { get; set; }
    public List<string> Reasons { get; } = new();
    public bool Regressed => Reasons.Count > 0;
}

public static class Regression
{
    /// <summary>读一份语料。direction 用 zh2en / en2zh，pack 是跑这份语料时启用的术语包。</summary>
    public static List<CorpusCase> Parse(IEnumerable<string> lines, string direction, string pack)
    {
        var list = new List<CorpusCase>();
        string section = "";
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.StartsWith('#'))
            {
                // 每个“# 标题”都是下面几句的分组；整份语料的说明（写着格式或“关键语义测试”的那行）不算
                var title = line.TrimStart('#').Trim();
                section = title.Contains("格式") || title.Contains("关键语义测试") ? "" : title;
                continue;
            }
            var parts = line.Split('\t');
            var source = parts[0].Trim();
            if (source.Length == 0) continue;
            var must = parts.Length > 1 ? parts[1].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            var reference = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
            var tags = parts.Length > 3 ? parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            list.Add(new CorpusCase(direction, pack, section, source, must, reference, tags));
        }
        return list;
    }

    /// <summary>
    /// 找出一份语料目录里的所有语料：根目录的 zh2en.tsv / en2zh.tsv 用默认术语包；
    /// packs/&lt;包 id&gt;.zh2en.tsv / packs/&lt;包 id&gt;.en2zh.tsv 用对应的术语包。
    /// </summary>
    public static List<CorpusCase> LoadDirectory(string dir, string defaultPack)
    {
        var all = new List<CorpusCase>();
        foreach (var d in new[] { "zh2en", "en2zh" })
        {
            var f = Path.Combine(dir, d + ".tsv");
            if (File.Exists(f)) all.AddRange(Parse(File.ReadAllLines(f), d, defaultPack));
        }
        var packs = Path.Combine(dir, "packs");
        if (Directory.Exists(packs))
            foreach (var f in Directory.GetFiles(packs, "*.tsv").OrderBy(x => x, StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(f); // cs2.en2zh
                var dot = name.LastIndexOf('.');
                if (dot <= 0) continue;
                var (pack, d) = (name[..dot], name[(dot + 1)..]);
                if (d is not ("zh2en" or "en2zh")) continue;
                all.AddRange(Parse(File.ReadAllLines(f), d, pack));
            }
        return all;
    }

    public static Direction ToDirection(string d) => d == "en2zh" ? Direction.EnToZh : Direction.ZhToEn;

    /// <summary>
    /// 译文缺了哪些关键词。关键词组内 / 表示任选其一（不分大小写）；! 开头表示不能出现
    /// （英文按整词比较，单个字母区分大小写，例如 !A 不会误伤 “a”）。
    /// </summary>
    public static string[] Missing(string translation, IReadOnlyList<string> must)
    {
        // 口语里的“俩 / 仨”就是“两个 / 三个”：找关键词时当成“两 / 三”（禁止词照原文比）
        var spoken = translation.Replace('俩', '两').Replace('仨', '三');
        return must.Where(m => m.StartsWith('!')
                ? Forbidden(translation, m[1..])
                : !m.Split('/').Any(alt => spoken.Contains(alt, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    private static bool Forbidden(string translation, string word)
    {
        if (word.Length == 0) return false;
        if (word.Any(c => c > 127)) return translation.Contains(word, StringComparison.Ordinal);
        return Regex.IsMatch(translation, @"\b" + Regex.Escape(word) + @"\b", word.Length == 1 ? RegexOptions.None : RegexOptions.IgnoreCase);
    }

    public static RegressionSummary Summarize(IReadOnlyList<CaseResult> cases)
    {
        var judged = cases.Where(c => !c.Manual).ToList();
        int runs = judged.Sum(c => c.Runs), failed = judged.Sum(c => c.FailedRuns);
        // 快查的句子不调用模型（0 ms），不算进翻译延迟
        var ms = cases.Where(c => c.Quick == "").SelectMany(c => c.Ms).OrderBy(x => x).ToList();
        return new RegressionSummary
        {
            Cases = cases.Count,
            Runs = runs,
            FailedRuns = failed,
            FailRate = runs == 0 ? 0 : (double)failed / runs,
            Unstable = judged.Count(c => c.Unstable),
            P50Ms = Percentile(ms, 0.5),
            P95Ms = Percentile(ms, 0.95),
            FailRateBySection = judged.GroupBy(SectionKey)
                .ToDictionary(g => g.Key, g => g.Sum(c => c.Runs) == 0 ? 0 : (double)g.Sum(c => c.FailedRuns) / g.Sum(c => c.Runs)),
        };
    }

    private static string SectionKey(CaseResult c) => $"{c.Direction}/{c.Pack}/{(c.Section == "" ? "-" : c.Section)}";

    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var i = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(i, 0, sorted.Count - 1)];
    }

    public static RegressionDiff Compare(RegressionReport baseline, RegressionReport now, RegressionThresholds? t = null)
    {
        t ??= new RegressionThresholds();
        var diff = new RegressionDiff();
        var before = baseline.Cases.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var c in now.Cases.Where(c => !c.Manual))
        {
            if (c.Unstable) diff.Unstable.Add(c);
            if (!before.TryGetValue(c.Id, out var b) || b.Manual) { diff.Added.Add(c); continue; }
            if (b.Pass && c.Fail) diff.Broken.Add((b, c));
            else if (b.Fail && c.Pass) diff.Fixed.Add((b, c));
        }

        // 只比较两边都有的句子的失败率，新增句子单独列出，不让“加了难句”被当成变差
        var common = now.Cases.Where(c => !c.Manual && before.TryGetValue(c.Id, out var b) && !b.Manual).ToList();
        var oldRate = Rate(common.Select(c => before[c.Id]));
        var newRate = Rate(common);
        diff.FailRateDelta = newRate - oldRate;

        if (diff.Broken.Count > 0) diff.Reasons.Add($"{diff.Broken.Count} 句原来每次都对，现在每次都错");
        if (diff.FailRateDelta > t.MaxFailRateIncrease + 1e-9)
            diff.Reasons.Add($"误译率从 {oldRate:P1} 升到 {newRate:P1}（超过 {t.MaxFailRateIncrease:P0}）");

        if (baseline.Env == now.Env && baseline.Summary.P50Ms > 0)
        {
            diff.P50Ratio = now.Summary.P50Ms / baseline.Summary.P50Ms;
            if (diff.P50Ratio > 1 + t.MaxP50Increase)
                diff.Reasons.Add($"翻译延迟中位数从 {baseline.Summary.P50Ms:F0} ms 变成 {now.Summary.P50Ms:F0} ms（慢了 {diff.P50Ratio - 1:P0}）");
        }
        return diff;
    }

    private static double Rate(IEnumerable<CaseResult> cases)
    {
        int runs = 0, failed = 0;
        foreach (var c in cases) { runs += c.Runs; failed += c.FailedRuns; }
        return runs == 0 ? 0 : (double)failed / runs;
    }

    /// <summary>把比较结果写成 Markdown（命令行打印、GitHub Actions 运行摘要都用它）。</summary>
    public static string ToMarkdown(RegressionReport baseline, RegressionReport now, RegressionDiff diff)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## 翻译回归测试：{(diff.Regressed ? "❌ 变差了" : "✅ 没有变差")}");
        sb.AppendLine();
        sb.AppendLine("| | 基线 | 本次 |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine($"| 模型 | {baseline.Translator} {baseline.Model} | {now.Translator} {now.Model} |");
        sb.AppendLine($"| 提示词指纹 | `{baseline.Fingerprint}` | `{now.Fingerprint}` |");
        sb.AppendLine($"| 句数 / 翻译次数 | {baseline.Summary.Cases} / {baseline.Summary.Runs} | {now.Summary.Cases} / {now.Summary.Runs} |");
        sb.AppendLine($"| 误译率 | {baseline.Summary.FailRate:P1} | {now.Summary.FailRate:P1} |");
        sb.AppendLine($"| 不稳定的句子 | {baseline.Summary.Unstable} | {now.Summary.Unstable} |");
        sb.AppendLine($"| 延迟 P50 / P95 | {baseline.Summary.P50Ms:F0} / {baseline.Summary.P95Ms:F0} ms（{baseline.Env}） | {now.Summary.P50Ms:F0} / {now.Summary.P95Ms:F0} ms（{now.Env}） |");
        sb.AppendLine();
        foreach (var r in diff.Reasons) sb.AppendLine($"- ❌ {r}");
        if (diff.P50Ratio == null) sb.AppendLine($"- 基线在 {baseline.Env}、本次在 {now.Env} 跑，网络不同，不比较延迟。");
        Section(sb, "原来对、现在错", diff.Broken.Select(p => Line(p.Now, p.Before)));
        Section(sb, "原来错、现在对", diff.Fixed.Select(p => Line(p.Now, p.Before)));
        Section(sb, "时对时错", diff.Unstable.Select(c => Line(c, null)));
        Section(sb, "新加的句子里没通过的", diff.Added.Where(c => !c.Pass).Select(c => Line(c, null)));
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, string title, IEnumerable<string> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine($"### {title}（{list.Count}）");
        foreach (var l in list) sb.AppendLine(l);
    }

    private static string Line(CaseResult c, CaseResult? before)
    {
        var miss = c.Missing.FirstOrDefault(m => m.Length > 0);
        var now = c.Translations.FirstOrDefault() ?? "";
        var s = $"- `{c.Direction}{(c.Pack == "" ? "" : "/" + c.Pack)}` {c.Source} → {now}";
        if (miss != null) s += $"（缺：{string.Join(" ", miss)}）";
        if (before != null && before.Translations.Count > 0) s += $"；基线：{before.Translations[0]}";
        return s;
    }

    /// <summary>词错误率（英文按词，大小写和标点不算；数字和英文数词不互换）：编辑距离 / 参考词数。</summary>
    public static double WordErrorRate(string reference, string hypothesis)
    {
        static string[] Words(string s) => Regex.Matches(s.ToLowerInvariant().Replace('’', '\''), "[a-z0-9']+").Select(m => m.Value).ToArray();
        var r = Words(reference);
        var h = Words(hypothesis);
        if (r.Length == 0) return h.Length == 0 ? 0 : 1;
        var d = new int[r.Length + 1, h.Length + 1];
        for (int i = 0; i <= r.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= h.Length; j++) d[0, j] = j;
        for (int i = 1; i <= r.Length; i++)
            for (int j = 1; j <= h.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
        return (double)d[r.Length, h.Length] / r.Length;
    }

    public static string ShortHash(string s)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..10];
}
