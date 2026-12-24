using System.Text;
using System.Text.Json;
using GVT.Core.Feedback;
using GVT.Core.Maintenance;

namespace GVT.Core.Config;

/// <summary>一条给内置术语包的改进建议（只含词条本身，不含录音、对话原文、Key）。</summary>
public sealed class TermSuggestion
{
    /// <summary>add = 内置包里没有的新词；change = 改了内置词的译法或写法；remove = 屏蔽了内置词。</summary>
    public string Kind { get; set; } = "add";
    /// <summary>适用的术语包（只在某个包里生效的词是那个包；所有包都生效的是当时用的包）。</summary>
    public string Pack { get; set; } = "";
    public string Zh { get; set; } = "";
    public string En { get; set; } = "";
    public List<string> ZhAliases { get; set; } = new();
    public List<string> EnAliases { get; set; } = new();
    public List<string> Misheard { get; set; } = new();
    /// <summary>日语、韩语叫法和别名（有的话）。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Names { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<string>>? Aliases { get; set; }
    public bool KeepOriginal { get; set; }
    /// <summary>改之前内置包里的说法（change / remove 时）。</summary>
    public string? BuiltInZh { get; set; }
    public string? BuiltInEn { get; set; }
    /// <summary>在对话记录里改正的（而不是在术语页手动加的）。</summary>
    public bool FromConversation { get; set; }
}

public sealed class TermSuggestionFile
{
    public int Schema { get; set; } = 1;
    public string AppVersion { get; set; } = "";
    public DateTime Created { get; set; }
    public List<TermSuggestion> Items { get; set; } = new();
}

/// <summary>
/// 把“我的术语”（尤其是在对话记录里改正的词）整理成给内置术语包的改进建议。
/// 只在用户勾选同意后生成；由用户自己在 GitHub 上提交（软件不在后台上传）。
/// </summary>
public static class TermSuggestions
{
    public const string ConversationNote = "对话记录里改正";
    public const string IssueBase = $"https://github.com/{UpdateChecker.Repo}/issues/new";
    /// <summary>浏览器和 GitHub 对地址长度有限制，超过就让用户把文件拖进 Issue。</summary>
    public const int MaxUrlLength = 7000;

    /// <summary>和内置包比较，列出“我的术语”里所有不同于内置的词条。feedback 用来认出哪些是在对话记录里改正的。</summary>
    public static List<TermSuggestion> Collect(TermStore store, IEnumerable<FeedbackRecord>? feedback = null)
    {
        var fixedWords = new HashSet<string>((feedback ?? Enumerable.Empty<FeedbackRecord>())
            .Where(f => !string.IsNullOrWhiteSpace(f.TermWord)).Select(f => f.TermWord.Trim()), StringComparer.OrdinalIgnoreCase);
        var current = store.Current.PackId;
        var list = new List<TermSuggestion>();
        foreach (var e in store.My.Entries.Where(e => !PlayerNames.IsPerson(e)))
        {
            var pack = string.IsNullOrWhiteSpace(e.Pack) ? current : e.Pack!;
            var builtIn = store.Build(pack, "", includeMine: false).Entries.FirstOrDefault(b => b.SameTerm(e));
            if (builtIn != null && !e.Disabled && Same(builtIn, e)) continue;
            list.Add(new TermSuggestion
            {
                Kind = e.Disabled ? "remove" : builtIn == null ? "add" : "change",
                Pack = pack,
                Zh = e.Zh.Trim(),
                En = e.En.Trim(),
                ZhAliases = e.ZhAliases.ToList(),
                EnAliases = e.EnAliases.ToList(),
                Misheard = e.Misheard.ToList(),
                Names = e.Names == null ? null : new(e.Names),
                Aliases = e.Aliases?.ToDictionary(p => p.Key, p => p.Value.ToList()),
                KeepOriginal = e.KeepOriginal,
                BuiltInZh = builtIn?.Zh,
                BuiltInEn = builtIn?.En,
                FromConversation = e.Note.Contains(ConversationNote) || fixedWords.Contains(e.En.Trim()) || fixedWords.Contains(e.Zh.Trim()),
            });
        }
        return list.OrderByDescending(s => s.FromConversation).ThenBy(s => s.Pack).ThenBy(s => s.En, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Same(GlossaryEntry a, GlossaryEntry b)
        => a.Zh.Trim() == b.Zh.Trim() && string.Equals(a.En.Trim(), b.En.Trim(), StringComparison.OrdinalIgnoreCase)
           && a.KeepOriginal == b.KeepOriginal
           && !b.Misheard.Except(a.Misheard, StringComparer.OrdinalIgnoreCase).Any()
           && !b.EnAliases.Except(a.EnAliases, StringComparer.OrdinalIgnoreCase).Any()
           && !b.ZhAliases.Except(a.ZhAliases).Any()
           && (b.Names ?? new()).All(p => a.Names?.GetValueOrDefault(p.Key) == p.Value)
           && (a.Names?.Count ?? 0) == (b.Names?.Count ?? 0)
           && (b.Aliases ?? new()).All(p => !p.Value.Except(a.AliasesIn(p.Key)).Any());

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string ToJson(IEnumerable<TermSuggestion> items, string appVersion)
        => JsonSerializer.Serialize(new TermSuggestionFile { AppVersion = appVersion, Created = DateTime.Now, Items = items.ToList() }, Json);

    public static TermSuggestionFile FromJson(string json)
        => JsonSerializer.Deserialize<TermSuggestionFile>(json, Json) ?? new TermSuggestionFile();

    /// <summary>一条建议写成表格的一行。</summary>
    public static string Describe(TermSuggestion s)
    {
        string target = s.KeepOriginal ? "（保留英文）" : s.Zh;
        var head = Head(s);
        var arrow = s.En.Length > 0 && target.Length > 0 ? $" → {target}" : "";
        var what = s.Kind switch
        {
            "remove" => $"屏蔽 {head} → {s.BuiltInZh ?? s.Zh}",
            "change" => $"{head}{arrow}（原来：{s.BuiltInEn} → {s.BuiltInZh}）",
            _ => $"{head}{arrow}",
        };
        if (s.Misheard.Count > 0) what += $"；常被听成：{string.Join("、", s.Misheard)}";
        if (s.EnAliases.Count > 0) what += $"；也说：{string.Join("、", s.EnAliases)}";
        foreach (var (lang, name) in s.Names ?? new()) what += $"；{GVT.Core.Language.Lang.Get(lang).Name}：{name}";
        return what;
    }

    /// <summary>Issue 正文（Markdown）。</summary>
    public static string IssueBody(IReadOnlyList<TermSuggestion> items, string appVersion, bool attachFile)
    {
        var sb = new StringBuilder();
        sb.AppendLine("软件里“帮助改进内置术语包”生成的建议（只含词条，不含录音、对话原文和 Key）。");
        sb.AppendLine();
        sb.AppendLine($"- 版本：{appVersion}");
        sb.AppendLine($"- 条数：{items.Count}（其中在对话记录里改正的 {items.Count(i => i.FromConversation)} 条）");
        sb.AppendLine();
        if (attachFile)
        {
            sb.AppendLine("条目较多，详见附上的建议文件（请把软件保存的 .json 文件拖到这里）。");
            return sb.ToString();
        }
        sb.AppendLine("| 术语包 | 类型 | 建议 | 来源 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var s in items)
            sb.AppendLine($"| {s.Pack} | {Kind(s.Kind)} | {Describe(s).Replace("|", "／")} | {(s.FromConversation ? "对话记录里改正" : "术语页")} |");
        sb.AppendLine();
        sb.AppendLine("<details><summary>机器可读</summary>");
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine(ToJson(items, appVersion));
        sb.AppendLine("```");
        sb.AppendLine("</details>");
        return sb.ToString();
    }

    private static string Kind(string k) => k switch { "remove" => "屏蔽", "change" => "修改", _ => "新增" };

    /// <summary>用哪个写法称呼这条建议：英文；只有中日韩叫法的词用其中一个。</summary>
    private static string Head(TermSuggestion s)
        => new[] { s.En, s.Zh }.Concat(s.Names?.Values ?? Enumerable.Empty<string>()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim() ?? "";

    /// <summary>
    /// 已经填好标题、标签和正文的“新建 Issue”地址。条目太多、地址太长时，正文改成“请附上文件”，attachFile 返回 true。
    /// </summary>
    public static string IssueUrl(IReadOnlyList<TermSuggestion> items, string appVersion, out bool attachFile)
    {
        var packs = string.Join("、", items.Select(i => i.Pack).Distinct());
        var title = $"术语建议：{packs}（{items.Count} 条）";
        string Url(bool attach) => $"{IssueBase}?labels=term-suggestion&title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(IssueBody(items, appVersion, attach))}";
        var url = Url(false);
        attachFile = url.Length > MaxUrlLength;
        return attachFile ? Url(true) : url;
    }

    /// <summary>
    /// 维护用：把很多人提交的建议汇总。同一个包里同一个英文词，按建议的中文分组，提的人越多越靠前。
    /// 返回 (包, 英文, 建议的中文, 提了几份, 是否在对话记录里改正过)。
    /// </summary>
    public static List<(string Pack, string En, string Zh, string Kind, int Count, bool FromConversation)> Aggregate(IEnumerable<TermSuggestionFile> files)
    {
        var votes = new Dictionary<(string, string, string, string), (int Count, bool Conv)>();
        foreach (var f in files)
            foreach (var s in f.Items.DistinctBy(s => (s.Pack, Head(s).ToLowerInvariant(), s.Zh, s.Kind)))
            {
                var key = (s.Pack, Head(s).ToLowerInvariant(), s.KeepOriginal ? s.En.Trim() : s.Zh.Trim(), s.Kind);
                votes.TryGetValue(key, out var v);
                votes[key] = (v.Count + 1, v.Conv || s.FromConversation);
            }
        return votes.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Key.Item4, kv.Value.Count, kv.Value.Conv))
            .OrderByDescending(x => x.Item5).ThenBy(x => x.Item1).ThenBy(x => x.Item2).ToList();
    }
}
