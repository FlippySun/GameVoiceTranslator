using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GVT.Core.Config;

public sealed class GlossaryEntry
{
    public string Zh { get; set; } = "";
    public string En { get; set; } = "";
    /// <summary>中文别名（俗称、简称），都翻成同一个英文。</summary>
    public List<string> ZhAliases { get; set; } = new();
    /// <summary>英文别名（队友可能说的其他说法，也可以是识别常见的错写法，如 Patriot XML），都翻成同一个中文。</summary>
    public List<string> EnAliases { get; set; } = new();
    /// <summary>识别服务常把它听成的错写法（如 阔剑 → 扩建）。只在翻译时用来纠正，不会交给识别服务。</summary>
    public List<string> Misheard { get; set; } = new();
    /// <summary>作为识别热词（只放游戏专有词：普通词当热词会把发音相近的词误改过来）。</summary>
    public bool Hotword { get; set; }
    /// <summary>分类：报点 / 动作 / 武器 / 配件 / 装备 / 物品 / 任务 / 地点 / 敌人 / 载具 / 其他（术语页分组用）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Category { get; set; }
    /// <summary>英译中时保留英文原名（枪名、型号之类没有通行中文叫法的专名），不硬翻成“枢机主教”。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepOriginal { get; set; }
    /// <summary>只用于“我的术语”：只在这个术语包里生效；空 = 所有包都生效。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Pack { get; set; }
    /// <summary>只用于“我的术语”：屏蔽内置包里的同一个词。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; set; }
    public string Note { get; set; } = "";

    /// <summary>英译中时这个词应该翻成什么：保留原名的就是英文本身。</summary>
    [JsonIgnore]
    public string ZhTarget => KeepOriginal || string.IsNullOrWhiteSpace(Zh) ? En : Zh;

    public GlossaryEntry Clone() => new()
    {
        Zh = Zh, En = En, ZhAliases = ZhAliases.ToList(), EnAliases = EnAliases.ToList(), Misheard = Misheard.ToList(),
        Hotword = Hotword, Category = Category, KeepOriginal = KeepOriginal, Pack = Pack, Disabled = Disabled, Note = Note,
    };

    /// <summary>是不是同一个词：英文（不分大小写）或中文相同。</summary>
    public bool SameTerm(GlossaryEntry o)
        => (!string.IsNullOrWhiteSpace(En) && string.Equals(En.Trim(), o.En.Trim(), StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(Zh) && !KeepOriginal && !o.KeepOriginal && Zh.Trim() == o.Zh.Trim());
}

/// <summary>
/// 当前生效的术语：基础包 → 游戏包 → 我的术语 合并后的结果，以及这个游戏的场景说明。
/// 词条可以在运行中整体替换（ReplaceWith），翻译器每句都读最新的。
/// </summary>
public sealed class Glossary
{
    private List<GlossaryEntry> _entries = new();

    public List<GlossaryEntry> Entries { get => Volatile.Read(ref _entries); set => Volatile.Write(ref _entries, value); }

    /// <summary>当前术语包 id / 名称。</summary>
    public string PackId { get; set; } = "";
    public string PackName { get; set; } = "";
    /// <summary>识别场景说明里的游戏名（中文 / 英文），如“《使命召唤》DMZ 模式”“Call of Duty: Modern Warfare 4 (DMZ mode)”。</summary>
    public string GameZh { get; set; } = "多人射击游戏";
    public string GameEn { get; set; } = "a multiplayer shooter game";
    /// <summary>队友情况（英文，可空），如“Teammates are often Australian.”，写进识别和翻译的场景说明。</summary>
    public string TeammateNote { get; set; } = "";

    /// <summary>旧版单文件词库（1.0.2 及以前的 glossary.json）。</summary>
    public static Glossary Load(string path)
    {
        if (!File.Exists(path)) return new Glossary();
        return JsonSerializer.Deserialize<Glossary>(File.ReadAllText(path), AppConfig.JsonOptions) ?? new Glossary();
    }

    private Dictionary<string, string> _callouts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>报点表（键已按 QuickTranslations.Normalize 归一化）：整句只说了这个时直接用中文，不调用翻译模型。</summary>
    public Dictionary<string, string> Callouts
    {
        get => Volatile.Read(ref _callouts);
        set => Volatile.Write(ref _callouts, new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase));
    }

    private int _revision;
    private (int Revision, string Value)? _signature;

    /// <summary>每次整体替换（换包、改术语）加一。</summary>
    [JsonIgnore] public int Revision => Volatile.Read(ref _revision);

    /// <summary>词条和报点表内容的哈希：本机译文快取用它判断术语有没有变过。</summary>
    [JsonIgnore] public string Signature
    {
        get
        {
            var rev = Revision;
            if (_signature is { } s && s.Revision == rev) return s.Value;
            var sb = new System.Text.StringBuilder(PackId).Append('|');
            foreach (var (a, b) in TermsFor(Direction.EnToZh).Concat(TermsFor(Direction.ZhToEn))) sb.Append(a).Append('>').Append(b).Append(';');
            foreach (var (k, v) in Callouts.OrderBy(p => p.Key, StringComparer.Ordinal)) sb.Append(k).Append('=').Append(v).Append(';');
            var value = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())))[..12];
            _signature = (rev, value);
            return value;
        }
    }

    /// <summary>换成另一份合并结果（词条、场景说明），已经拿着这个对象的翻译器下一句就用新的。</summary>
    public void ReplaceWith(Glossary other)
    {
        PackId = other.PackId;
        PackName = other.PackName;
        GameZh = other.GameZh;
        GameEn = other.GameEn;
        TeammateNote = other.TeammateNote;
        Entries = other.Entries.ToList();
        Callouts = other.Callouts;
        Interlocked.Increment(ref _revision);
    }

    private static bool HasCjk(string s) => s.Any(GVT.Core.Pipeline.TextUtil.IsCjk);

    /// <summary>需要保留英文原名的词（小写，含别名），中文译文里出现它们不算“夹带英文”。</summary>
    public IReadOnlySet<string> KeepOriginalWords()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries.Where(e => e.KeepOriginal))
            foreach (var form in new[] { e.En }.Concat(e.EnAliases))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(form, "[A-Za-z][A-Za-z']*"))
                    set.Add(m.Value);
        return set;
    }

    /// <summary>qwen-mt 的 terms 列表（source→target）。</summary>
    public List<(string Source, string Target)> TermsFor(Direction direction)
    {
        var list = new List<(string, string)>();
        foreach (var e in Entries)
        {
            if (string.IsNullOrWhiteSpace(e.En) || (string.IsNullOrWhiteSpace(e.Zh) && !e.KeepOriginal)) continue;
            if (direction == Direction.ZhToEn)
            {
                if (string.IsNullOrWhiteSpace(e.Zh)) continue;
                list.Add((e.Zh, e.En));
                list.AddRange(e.ZhAliases.Concat(e.Misheard.Where(HasCjk)).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => (a, e.En)));
            }
            else
            {
                list.Add((e.En, e.ZhTarget));
                // 英文的错写法（Patriot XML → Patriot XMR）也映射到正确译法
                list.AddRange(e.EnAliases.Concat(e.Misheard.Where(m => !HasCjk(m))).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => (a, e.ZhTarget)));
            }
        }
        return list;
    }

    /// <summary>识别热词：标了 Hotword 的词条的正确写法（中文：本名+别名；英文：本名+别名），不含 Misheard。</summary>
    public Dictionary<string, int> HotwordsFor(Direction direction, int weight = 4)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries.Where(e => e.Hotword))
        {
            var words = direction == Direction.ZhToEn ? new[] { e.Zh }.Concat(e.ZhAliases) : new[] { e.En }.Concat(e.EnAliases);
            // 中文热词只要含汉字的写法（保留英文原名的词条，Zh 可能就是英文）；
            // 队友名字例外：说中文时也常直接叫英文 ID
            bool person = PlayerNames.IsPerson(e);
            if (person && direction == Direction.ZhToEn) words = words.Append(e.En);
            foreach (var w in words.Select(w => w.Trim()).Where(w => w.Length >= 2 && (person || direction == Direction.EnToZh || HasCjk(w)))) d[w] = weight;
        }
        return d;
    }

    /// <summary>术语里本身就是一个单词的说法（contract、chopper、claymore…），小写。队友单独喊出这个词时也要播报。</summary>
    public IReadOnlySet<string> SingleWordTerms(Direction direction)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries)
        {
            var forms = direction == Direction.EnToZh ? new[] { e.En }.Concat(e.EnAliases) : new[] { e.Zh }.Concat(e.ZhAliases);
            foreach (var w in forms.Select(f => f.Trim().ToLowerInvariant()))
                if (w.Length >= 3 && w.All(c => char.IsLetter(c) || c == '\'')) set.Add(w);
        }
        return set;
    }

    /// <summary>
    /// 英译中时译文里“凭空多出来”的游戏词：译文含某个术语的中文（如 撤离点），但原句里没有它的任何英文说法的关键词。
    /// 只查三个字以上的专有词和“撤离”（两个字的常用词如 物资、背包 太容易误报）。返回第一个这样的中文词，没有返回 null。
    /// 例：“I think Ryan and Talia are headed to get.” → “正往撤离点去”，原句没有 exfil / extraction。
    /// </summary>
    public string? InventedTerm(string source, string translation)
    {
        var srcWords = System.Text.RegularExpressions.Regex.Matches(source.ToLowerInvariant(), "[a-z]+").Select(m => m.Value).ToList();
        string? invented = null;
        foreach (var e in Entries.Where(e => !PlayerNames.IsPerson(e)))
        {
            var zhForms = new[] { e.Zh }.Concat(e.ZhAliases)
                .Where(z => !string.IsNullOrWhiteSpace(z) && (z.Length >= 3 || z == "撤离") && !z.Any(c => c is >= 'A' and <= 'z'));
            var hit = zhForms.Where(translation.Contains).OrderByDescending(z => z.Length).FirstOrDefault();
            if (hit == null || (invented != null && invented.Length >= hit.Length)) continue;
            // 原句里出现这个术语任何英文说法里的一个实词（4 个字母以上），就算有出处
            var keys = new[] { e.En }.Concat(e.EnAliases)
                .SelectMany(en => System.Text.RegularExpressions.Regex.Matches(en.ToLowerInvariant(), "[a-z]+").Select(m => m.Value))
                .Where(w => w.Length >= 4);
            if (!keys.Any(k => srcWords.Any(s => SameWord(s, k)))) invented = hit;
        }
        return invented;

        // 词形变化（extract / extracting、plate / plates）：前 5 个字母相同（短词整词相同）就算同一个词
        static bool SameWord(string a, string b)
        {
            int n = Math.Min(5, Math.Min(a.Length, b.Length));
            return n >= 4 && (a.Length >= 5 && b.Length >= 5 ? a[..5] == b[..5] : a == b);
        }
    }

    /// <summary>
    /// 给大模型识别（qwen3-asr / qwen-audio）的场景说明：一句话交代场景，再列出常用词。
    /// 写成自然语言而不是干巴巴的词表，降低听不清时把词表原样吐出来的风险。最多约 380 字。
    /// </summary>
    public string AsrScenePromptFor(Direction direction, int maxChars = 380)
    {
        var head = direction == Direction.ZhToEn
            ? $"这是{GameZh}的组队语音，玩家用中文口语交流战术、报点和物资，句子通常很短。常用词有："
            : $"Team voice chat in {GameEn}. {(string.IsNullOrWhiteSpace(TeammateNote) ? "" : TeammateNote.Trim() + " ")}Teammates speak casual, short English about tactics, callouts and loot. Common words: ";
        // 队友那一路不带名单：实测名字本来就认得出，带了反而让别的句子跟着变（docs/research/player-names.md）
        var entries = direction == Direction.ZhToEn ? Entries : Entries.Where(e => !PlayerNames.IsPerson(e)).ToList();
        var words = direction == Direction.ZhToEn
            ? entries.Where(e => e.Hotword).Select(e => e.Zh).Concat(entries.Select(e => e.Zh))
            : entries.Where(e => e.Hotword).Select(e => e.En).Concat(entries.Select(e => e.En));
        var sep = direction == Direction.ZhToEn ? "、" : ", ";
        var sb = new StringBuilder(head);
        int n = 0;
        foreach (var w in words.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (sb.Length + w.Length + 2 > maxChars) break;
            if (n++ > 0) sb.Append(sep);
            sb.Append(w);
        }
        sb.Append(direction == Direction.ZhToEn ? "。" : ".");
        return sb.ToString();
    }

    /// <summary>识别上下文词表（fun-asr-realtime 的 input.context，每轮最多 400 字）。</summary>
    public string AsrContextFor(Direction direction, int maxChars = 380)
    {
        var words = direction == Direction.ZhToEn
            ? Entries.SelectMany(e => new[] { e.Zh }.Concat(e.ZhAliases)).Concat(Entries.Select(e => e.En))
            : Entries.Where(e => !PlayerNames.IsPerson(e)).SelectMany(e => new[] { e.En }.Concat(e.EnAliases));
        var sb = new StringBuilder();
        foreach (var w in words.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct())
        {
            if (sb.Length + w.Length + 1 > maxChars) break;
            if (sb.Length > 0) sb.Append('，');
            sb.Append(w);
        }
        return sb.ToString();
    }
}

public enum Direction { ZhToEn, EnToZh }
