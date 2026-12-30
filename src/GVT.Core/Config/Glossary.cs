using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GVT.Core.Language;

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

    /// <summary>中英以外语言的叫法（语种代码 → 名称），如 "ja": "グレネード"。中英仍用 Zh / En。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Names { get; set; }
    /// <summary>中英以外语言的别名（语种代码 → 列表）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<string>>? Aliases { get; set; }

    /// <summary>这个词在某种语言里叫什么；没有时返回空串。</summary>
    public string NameIn(string lang) => lang switch
    {
        Lang.Zh => Zh,
        Lang.En => En,
        _ => Names?.GetValueOrDefault(lang) ?? "",
    };

    public IReadOnlyList<string> AliasesIn(string lang) => lang switch
    {
        Lang.Zh => ZhAliases,
        Lang.En => EnAliases,
        _ => Aliases?.GetValueOrDefault(lang) ?? (IReadOnlyList<string>)Array.Empty<string>(),
    };

    /// <summary>
    /// 翻成某种语言时这个词应该写成什么；这种语言没有叫法时返回空串（不给模型这条术语）。
    /// “保留英文原名”是说中文里没有通行叫法：译成中文时用英文；日语、韩语有自己的叫法（多为片假名、谚文音译）就用它，没有才用英文。
    /// </summary>
    public string TargetIn(string lang)
    {
        if (lang == Lang.En) return En;
        if (lang == Lang.Zh) return KeepOriginal || string.IsNullOrWhiteSpace(Zh) ? En : Zh;
        var name = NameIn(lang);
        return string.IsNullOrWhiteSpace(name) && KeepOriginal ? En : name;
    }

    /// <summary>说这种语言时这个词可能出现的写法（本名 + 别名）。保留原名的词，日韩玩家也常直接说英文名。</summary>
    public IEnumerable<string> FormsIn(string lang)
    {
        var forms = new[] { NameIn(lang) }.Concat(AliasesIn(lang));
        if (lang is not (Lang.Zh or Lang.En) && KeepOriginal) forms = forms.Append(En);
        // 队友名单里的“简称”什么语言都可能填（日语、韩语、俄语昵称也填在那儿）
        if (lang is Lang.Ja or Lang.Ko or Lang.Ru && PlayerNames.IsPerson(this)) forms = forms.Concat(EnAliases);
        return forms.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>英译中时这个词应该翻成什么：保留原名的就是英文本身。</summary>
    [JsonIgnore]
    public string ZhTarget => TargetIn(Lang.Zh);

    public GlossaryEntry Clone() => new()
    {
        Zh = Zh, En = En, ZhAliases = ZhAliases.ToList(), EnAliases = EnAliases.ToList(), Misheard = Misheard.ToList(),
        Hotword = Hotword, Category = Category, KeepOriginal = KeepOriginal, Pack = Pack, Disabled = Disabled, Note = Note,
        Names = Names == null ? null : new(Names),
        Aliases = Aliases?.ToDictionary(p => p.Key, p => p.Value.ToList()),
    };

    /// <summary>
    /// 覆盖同一个词时，这条没写的语言沿用被覆盖词条的叫法和别名：旧版里改过的内置词条只有中英文，
    /// 整条换掉会让日语、韩语的内置叫法跟着丢失。
    /// </summary>
    public void InheritNames(GlossaryEntry from)
    {
        var langs = (from.Names?.Keys ?? Enumerable.Empty<string>()).Concat(from.Aliases?.Keys ?? Enumerable.Empty<string>()).Distinct().ToList();
        foreach (var lang in langs)
            if (NameIn(lang).Length == 0 && AliasesIn(lang).Count == 0) SetNames(lang, from.NameIn(lang), from.AliasesIn(lang));
    }

    /// <summary>写入某种语言的叫法和别名（空 = 删掉这种语言的）。中英写到 Zh / En 上。</summary>
    public void SetNames(string lang, string name, IReadOnlyList<string> aliases)
    {
        name = name.Trim();
        if (lang == Lang.Zh) { Zh = name; ZhAliases = aliases.ToList(); return; }
        if (lang == Lang.En) { En = name; EnAliases = aliases.ToList(); return; }
        var names = Names == null ? new Dictionary<string, string>() : new(Names);
        var others = Aliases == null ? new Dictionary<string, List<string>>() : new(Aliases);
        if (name.Length > 0) names[lang] = name; else names.Remove(lang);
        if (aliases.Count > 0) others[lang] = aliases.ToList(); else others.Remove(lang);
        Names = names.Count > 0 ? names : null;
        Aliases = others.Count > 0 ? others : null;
    }

    /// <summary>是不是同一个词：英文（不分大小写）或中文相同；中英都没填的词（只有日语、韩语叫法）按这两种叫法认。</summary>
    public bool SameTerm(GlossaryEntry o)
        => (!string.IsNullOrWhiteSpace(En) && string.Equals(En.Trim(), o.En.Trim(), StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(Zh) && !KeepOriginal && !o.KeepOriginal && Zh.Trim() == o.Zh.Trim())
        || (string.IsNullOrWhiteSpace(En) && string.IsNullOrWhiteSpace(Zh) && Names != null
            && Names.Any(p => string.Equals(o.NameIn(p.Key).Trim(), p.Value.Trim(), StringComparison.OrdinalIgnoreCase)));

    /// <summary>提示里用来称呼这个词：英文，没有就用中文、日语或韩语叫法。</summary>
    [JsonIgnore]
    public string Label => new[] { En, Zh }.Concat(Names?.Values ?? Enumerable.Empty<string>()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "";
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

    /// <summary>报点表（英文 → 中文，键已按 QuickTranslations.Normalize 归一化）：整句只说了这个时直接用译文，不调用翻译模型。</summary>
    public Dictionary<string, string> Callouts
    {
        get => Volatile.Read(ref _callouts);
        set => Volatile.Write(ref _callouts, new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase));
    }

    private Dictionary<string, Dictionary<string, string>> _calloutNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>报点表里中英以外语言的说法：归一化英文 → (语种 → 说法)。</summary>
    public Dictionary<string, Dictionary<string, string>> CalloutNames
    {
        get => Volatile.Read(ref _calloutNames);
        set => Volatile.Write(ref _calloutNames, new Dictionary<string, Dictionary<string, string>>(value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>某个翻译方向的报点表：原话（按源语言归一化）→ 目标语言说法。两边都有说法的才算。</summary>
    public Dictionary<string, string> CalloutsFor(Direction direction)
    {
        if (direction == Direction.EnToZh) return Callouts;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Callouts.Keys.Concat(CalloutNames.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var from = Phrase(key, direction.From);
            var to = Phrase(key, direction.To);
            if (from.Length == 0 || to.Length == 0) continue;
            result.TryAdd(GVT.Core.Pipeline.QuickTranslations.Normalize(from), to);
        }
        return result;

        string Phrase(string key, string lang) => lang switch
        {
            Lang.En => key,
            Lang.Zh => Callouts.GetValueOrDefault(key) ?? "",
            _ => CalloutNames.GetValueOrDefault(key)?.GetValueOrDefault(lang) ?? "",
        };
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
            foreach (var e in Entries.Where(e => e.Names != null || e.Aliases != null))
            {
                foreach (var (l, n) in e.Names ?? new()) sb.Append(e.En).Append(l).Append(n).Append(';');
                foreach (var (l, a) in e.Aliases ?? new()) sb.Append(e.En).Append(l).Append(string.Join(',', a)).Append(';');
            }
            foreach (var (k, v) in CalloutNames.OrderBy(p => p.Key, StringComparer.Ordinal))
                foreach (var (l, n) in v) sb.Append(k).Append(l).Append(n).Append(';');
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
        CalloutNames = other.CalloutNames;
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
        bool involvesChinese = direction.From == Lang.Zh || direction.To == Lang.Zh;
        foreach (var e in Entries)
        {
            // 没写中文的词条不用在有中文的方向上（保留原名的除外：译成中文就用英文）
            if (involvesChinese && string.IsNullOrWhiteSpace(e.Zh) && !e.KeepOriginal) continue;
            var target = e.TargetIn(direction.To);
            if (string.IsNullOrWhiteSpace(target)) continue;
            var forms = e.FormsIn(direction.From).ToList();
            // 说中文时不认“保留原名”词条里空着的中文写法
            if (direction.From == Lang.Zh && string.IsNullOrWhiteSpace(e.Zh)) continue;
            // 识别常听错的写法（阔剑 → 扩建、Patriot XML）也映射到正确译法，按文字归到对应语言
            forms.AddRange(e.Misheard.Where(m => !string.IsNullOrWhiteSpace(m) && MisheardBelongs(m, direction.From)));
            list.AddRange(forms.Select(f => (f, target)));
        }
        return list;
    }

    private static bool MisheardBelongs(string form, string lang) => lang switch
    {
        Lang.Zh => HasCjk(form),
        Lang.En => !HasCjk(form),
        Lang.Ja => LanguageText.HasKana(form),
        Lang.Ko => LanguageText.HasHangul(form),
        Lang.Ru => LanguageText.HasCyrillic(form),
        _ => false,
    };

    /// <summary>识别热词：标了 Hotword 的词条里“说的那种语言”的写法（本名+别名），不含 Misheard。</summary>
    public Dictionary<string, int> HotwordsFor(Direction direction, int weight = 4)
    {
        var lang = direction.From;
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries.Where(e => e.Hotword))
        {
            var words = e.FormsIn(lang);
            // 队友名字例外：说中文、日语、韩语时也常直接叫英文 ID
            bool person = PlayerNames.IsPerson(e);
            if (person && lang != Lang.En) words = words.Append(e.En);
            // 中文热词只要含汉字的写法（保留英文原名的词条，Zh 可能就是英文）
            foreach (var w in words.Select(w => w.Trim()).Where(w => w.Length >= 2 && (person || lang != Lang.Zh || HasCjk(w)))) d[w] = weight;
        }
        return d;
    }

    /// <summary>术语里本身就是一个单词的说法（contract、chopper、claymore…），小写。队友单独喊出这个词时也要播报。</summary>
    public IReadOnlySet<string> SingleWordTerms(Direction direction)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int min = direction.From is Lang.Ja or Lang.Ko ? 2 : 3;
        foreach (var e in Entries)
            foreach (var w in e.FormsIn(direction.From).Select(f => f.Trim().ToLowerInvariant()))
                if (w.Length >= min && w.All(c => char.IsLetter(c) || c == '\'')) set.Add(w);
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
        // 没写英文的词（只改过日语、韩语叫法）没有“出处”可查
        foreach (var e in Entries.Where(e => !PlayerNames.IsPerson(e) && !string.IsNullOrWhiteSpace(e.En)))
        {
            var zhForms = new[] { e.Zh }.Concat(e.ZhAliases)
                .Where(z => !string.IsNullOrWhiteSpace(z) && (z.Length >= 3 || z == "撤离") && !z.Any(c => c is >= 'A' and <= 'z'));
            var hit = zhForms.Where(translation.Contains).OrderByDescending(z => z.Length).FirstOrDefault();
            if (hit == null || (invented != null && invented.Length >= hit.Length)) continue;
            // 原句里出现这个术语任何英文说法里的一个实词（4 个字母以上），就算有出处
            var forms = new[] { e.En }.Concat(e.EnAliases).Select(en => System.Text.RegularExpressions.Regex.Matches(en.ToLowerInvariant(), "[a-z]+").Select(m => m.Value).ToList()).ToList();
            var keys = forms.SelectMany(w => w).Where(w => w.Length >= 4);
            if (!keys.Any(k => srcWords.Any(s => SameWord(s, k))) && !forms.Any(f => Says(string.Concat(f)))) invented = hit;
        }
        return invented;

        // 短词和拆开写的说法（FOB、med kits）：整个说法出现在原句里（忽略空格、连字符和末尾的复数）也算有出处
        bool Says(string form)
        {
            if (form.Length < 2) return false;
            for (int i = 0; i < srcWords.Count; i++)
            {
                var run = "";
                for (int j = i; j < srcWords.Count && run.Length < form.Length; j++)
                {
                    run += srcWords[j];
                    if (run == form || run == form + "s") return true;
                }
            }
            return false;
        }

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
        var lang = direction.From;
        var head = lang switch
        {
            Lang.Zh => $"这是{GameZh}的组队语音，玩家用中文口语交流战术、报点和物资，句子通常很短。常用词有：",
            Lang.Ja => $"これは{GameEn}のチームボイスチャットです。戦術や敵の位置、物資について短い日本語で話します。よく出る言葉：",
            Lang.Ko => $"{GameEn} 팀 음성 채팅입니다. 전술, 적 위치, 아이템에 대해 짧은 한국어로 말합니다. 자주 쓰는 말: ",
            Lang.Ru => $"Командный голосовой чат в {GameEn}. Игроки коротко говорят по-русски о тактике, позициях и луте. Частые слова: ",
            _ =>$"Team voice chat in {GameEn}. {(string.IsNullOrWhiteSpace(TeammateNote) ? "" : TeammateNote.Trim() + " ")}Teammates speak casual, short English about tactics, callouts and loot. Common words: ",
        };
        // 队友那一路不带名单：实测名字本来就认得出，带了反而让别的句子跟着变（docs/research/player-names.md）
        var entries = lang == Lang.Zh ? Entries : Entries.Where(e => !PlayerNames.IsPerson(e)).ToList();
        var words = entries.Where(e => e.Hotword).Select(e => e.NameIn(lang)).Concat(entries.Select(e => e.NameIn(lang)));
        var sep = lang is Lang.Zh or Lang.Ja ? "、" : ", ";
        var sb = new StringBuilder(head);
        int n = 0;
        foreach (var w in words.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (sb.Length + w.Length + 2 > maxChars) break;
            if (n++ > 0) sb.Append(sep);
            sb.Append(w);
        }
        sb.Append(lang is Lang.Zh or Lang.Ja ? "。" : ".");
        return sb.ToString();
    }

    /// <summary>识别上下文词表（fun-asr-realtime 的 input.context，每轮最多 400 字）。</summary>
    public string AsrContextFor(Direction direction, int maxChars = 380)
    {
        var words = direction.From == Lang.Zh
            ? Entries.SelectMany(e => e.FormsIn(Lang.Zh)).Concat(Entries.Select(e => e.En))
            : Entries.Where(e => !PlayerNames.IsPerson(e)).SelectMany(e => e.FormsIn(direction.From));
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

/// <summary>翻译方向：说的语言 → 要变成的语言（语种代码见 <see cref="Lang"/>）。</summary>
public readonly record struct Direction(string From, string To)
{
    public static Direction ZhToEn { get; } = new(Lang.Zh, Lang.En);
    public static Direction EnToZh { get; } = new(Lang.En, Lang.Zh);
    public override string ToString() => $"{From}→{To}";
}
