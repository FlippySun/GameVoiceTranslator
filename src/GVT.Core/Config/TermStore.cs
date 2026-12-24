using System.Reflection;
using System.Text.Json;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Config;

/// <summary>一个游戏的术语包。内置包编进程序（Terms/Packs/*.json），导入的包放在配置目录的 packs 文件夹。</summary>
public sealed class TermPack
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>作者（社区术语包用，可空）。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? Author { get; set; }
    /// <summary>先加载哪个包（例如游戏包在“通用射击游戏”的基础上叠加）。</summary>
    public string? Extends { get; set; }
    /// <summary>识别 / 翻译场景说明里的游戏名。</summary>
    public string GameZh { get; set; } = "";
    public string GameEn { get; set; } = "";
    /// <summary>这个游戏的进程名（任务管理器里看到的，不带 .exe，可空）：玩这个游戏时自动换成这个包。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Processes { get; set; }
    public List<GlossaryEntry> Entries { get; set; } = new();
    /// <summary>
    /// 报点表（可选）：队友整句只说了这个（英文，不分大小写，标点和开头的 uh / yo 之类不算）时直接用这个中文，不调用翻译模型。
    /// 例：“left” → “左边”，“one shot” → “他残血了”。继承的包先合并，后面的包同名覆盖；中文留空表示取消继承来的这一条。
    /// </summary>
    public Dictionary<string, string> Callouts { get; set; } = new();
    /// <summary>
    /// 报点表里中英以外语言的说法（可选），按英文原话归类：{ "left": { "ja": "左", "ko": "왼쪽" } }。
    /// 合并规则同 <see cref="Callouts"/>；某种语言留空表示取消继承来的这一条。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<string, string>>? CalloutNames { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool BuiltIn { get; set; }

    public override string ToString() => GVT.Core.Localization.Loc.T(Name);
}

/// <summary>“我的术语”文件：用户自己加的、改写内置的、屏蔽内置的词条。</summary>
public sealed class MyTerms
{
    public List<GlossaryEntry> Entries { get; set; } = new();
    /// <summary>1 = 已把以前自己加的中文术语一次性打开“用来帮助识别”（1.0.7 起新加的术语默认打开）。</summary>
    public int HotwordDefaultsVersion { get; set; }
}

/// <summary>
/// 术语：内置包 + 导入包 + 我的术语，合并成当前生效的 Glossary。
/// 合并顺序：Extends 链上的基础包 → 当前包 → 我的术语（同一个词后者覆盖前者；我的术语可以 Disabled 屏蔽内置词）。
/// </summary>
public sealed class TermStore
{
    public const string DefaultPackId = "cod";
    public const string MigratedTeammateNote = "Teammates are often Australian.";

    private readonly string _configDir;
    private readonly Dictionary<string, TermPack> _packs = new(StringComparer.OrdinalIgnoreCase);

    public TermStore(string configDir)
    {
        _configDir = configDir;
        Reload();
    }

    public string UserPacksDirectory => Path.Combine(_configDir, "packs");
    public string MyTermsPath => Path.Combine(_configDir, "my-terms.json");

    public IReadOnlyCollection<TermPack> Packs => _packs.Values;
    public MyTerms My { get; private set; } = new();

    /// <summary>当前生效的术语（同一个对象会被原地更新，翻译器拿着它就能看到修改）。</summary>
    public Glossary Current { get; } = new();

    /// <summary>我的术语改动后触发（参数：新的合并结果已经写进 Current）。</summary>
    public event Action? Changed;

    public TermPack? Find(string? id) => id != null && _packs.TryGetValue(id, out var p) ? p : null;

    /// <summary>按配置里的当前游戏包合并好的术语（回放工具等不需要编辑术语的地方用）。</summary>
    public static Glossary LoadActive(AppConfig cfg) => new TermStore(AppConfig.ConfigDirectory).Activate(cfg.Terms.ActivePack, cfg.Terms.TeammateNote);

    public void Reload()
    {
        _packs.Clear();
        foreach (var p in LoadBuiltInPacks()) _packs[p.Id] = p;
        if (Directory.Exists(UserPacksDirectory))
            foreach (var f in Directory.EnumerateFiles(UserPacksDirectory, "*.json"))
            {
                try
                {
                    var p = JsonSerializer.Deserialize<TermPack>(File.ReadAllText(f), AppConfig.JsonOptions);
                    if (p == null || string.IsNullOrWhiteSpace(p.Id) || _packs.TryGetValue(p.Id, out var e) && e.BuiltIn) continue;
                    _packs[p.Id] = p;
                }
                catch (Exception ex) { Log.Warn($"术语包 {Path.GetFileName(f)} 读取失败：{ex.Message}"); }
            }
        My = SafeFile.ReadJson<MyTerms>(MyTermsPath, AppConfig.JsonOptions) ?? new MyTerms();
        My.Entries ??= new();
        MigrateHotwordDefaults();
    }

    public static List<TermPack> LoadBuiltInPacks()
    {
        var asm = typeof(TermStore).Assembly;
        var list = new List<TermPack>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".Terms.Packs.") && n.EndsWith(".json")))
        {
            using var s = asm.GetManifestResourceStream(name)!;
            var p = JsonSerializer.Deserialize<TermPack>(s, AppConfig.JsonOptions);
            if (p == null) continue;
            p.BuiltIn = true;
            list.Add(p);
        }
        return list;
    }

    /// <summary>按包 id 和队友情况重新合并，写进 Current。</summary>
    public Glossary Activate(string? packId, string teammateNote)
    {
        Current.ReplaceWith(Build(packId, teammateNote));
        return Current;
    }

    /// <summary>重新合并当前包（我的术语改了之后调用）。</summary>
    public void Refresh()
    {
        Current.ReplaceWith(Build(Current.PackId, Current.TeammateNote));
        Changed?.Invoke();
    }

    public Glossary Build(string? packId, string teammateNote, bool includeMine = true)
    {
        var pack = Find(packId) ?? Find(DefaultPackId) ?? _packs.Values.FirstOrDefault() ?? new TermPack { Id = "empty", Name = T("（无）") };
        var chain = new List<TermPack>();
        for (var p = pack; p != null && !chain.Contains(p) && chain.Count < 8; p = Find(p.Extends)) chain.Insert(0, p);

        var merged = new List<GlossaryEntry>();
        foreach (var p in chain)
            foreach (var e in p.Entries) Overlay(merged, e.Clone());
        foreach (var e in (includeMine ? My.Entries : new List<GlossaryEntry>()).Where(e => string.IsNullOrWhiteSpace(e.Pack) || chain.Any(p => string.Equals(p.Id, e.Pack, StringComparison.OrdinalIgnoreCase))))
        {
            if (e.Disabled) merged.RemoveAll(m => m.SameTerm(e));
            else Overlay(merged, e.Clone());
        }

        var callouts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in chain)
            foreach (var (en, zh) in p.Callouts)
            {
                var key = QuickTranslations.Normalize(en);
                if (key.Length == 0) continue;
                if (string.IsNullOrWhiteSpace(zh)) callouts.Remove(key); else callouts[key] = zh.Trim();
            }

        var calloutNames = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in chain)
        {
            // 这个包取消了某条中文报点：继承来的其他语言说法也一起取消
            foreach (var (en, zh) in p.Callouts)
                if (string.IsNullOrWhiteSpace(zh)) calloutNames.Remove(QuickTranslations.Normalize(en));
            foreach (var (en, names) in p.CalloutNames ?? new())
            {
                var key = QuickTranslations.Normalize(en);
                if (key.Length == 0) continue;
                if (!calloutNames.TryGetValue(key, out var mine)) calloutNames[key] = mine = new();
                foreach (var (lang, text) in names)
                    if (string.IsNullOrWhiteSpace(text)) mine.Remove(lang); else mine[lang] = text.Trim();
            }
        }

        var game = chain.LastOrDefault(p => !string.IsNullOrWhiteSpace(p.GameEn));
        return new Glossary
        {
            PackId = pack.Id,
            PackName = pack.Name,
            GameZh = game?.GameZh is { Length: > 0 } gz ? gz : "多人射击游戏",
            GameEn = game?.GameEn ?? "a multiplayer shooter game",
            TeammateNote = teammateNote?.Trim() ?? "",
            Entries = merged,
            Callouts = callouts,
            CalloutNames = calloutNames,
        };

        static void Overlay(List<GlossaryEntry> list, GlossaryEntry e)
        {
            int i = list.FindIndex(m => m.SameTerm(e));
            if (i < 0) { list.Add(e); return; }
            e.InheritNames(list[i]);
            list[i] = e;
        }
    }

    /// <summary>
    /// 1.0.7 之前新加术语时“用来帮助识别”默认关，用户基本不会想到去开，自己加的词就一直识别不出来
    /// （实测：“铁卫”没进热词表时 5 次说在句子里全被识别成“铁位”，打开后 8/8 正确，其余 136 句不受影响）。
    /// 一次性把自己写的中文叫法打开（包括给内置词换了个中文名，例如内置“巨像 → Colossus”改成“铁卫”：
    /// 按英文名覆盖了内置词条，连内置的热词设置也被覆盖成了关）。中文写法本身就是内置词的（例如“物资”），沿用内置包的设置，不动。
    /// </summary>
    private void MigrateHotwordDefaults()
    {
        if (My.HotwordDefaultsVersion >= 1) return;
        var builtInZh = _packs.Values.Where(p => p.BuiltIn).SelectMany(p => p.Entries)
            .Where(b => !b.KeepOriginal).SelectMany(b => new[] { b.Zh }.Concat(b.ZhAliases)).Select(z => z.Trim()).ToHashSet();
        int n = 0;
        foreach (var e in My.Entries)
        {
            if (e.Hotword || e.Disabled || !e.Zh.Any(GVT.Core.Pipeline.TextUtil.IsCjk)) continue;
            if (builtInZh.Contains(e.Zh.Trim())) continue;
            e.Hotword = true;
            n++;
        }
        My.HotwordDefaultsVersion = 1;
        if (!File.Exists(MyTermsPath)) return;
        try
        {
            SafeFile.WriteAllText(MyTermsPath, JsonSerializer.Serialize(My, AppConfig.JsonOptions));
            if (n > 0) Log.Info($"已为 {n} 个自己加的术语打开“用来帮助识别”");
        }
        catch (Exception ex) { Log.Warn("保存我的术语失败：" + ex.Message); }
    }

    // ---------- 我的术语 ----------

    public void SaveMy()
    {
        SafeFile.WriteAllText(MyTermsPath, JsonSerializer.Serialize(My, AppConfig.JsonOptions));
        Refresh();
    }

    /// <summary>新增或替换一条我的术语（按 SameTerm + 同一个 Pack 范围匹配）。</summary>
    public void UpsertMy(GlossaryEntry entry, GlossaryEntry? replacing = null)
    {
        if (replacing != null) My.Entries.Remove(replacing);
        My.Entries.RemoveAll(m => m.SameTerm(entry) && string.Equals(m.Pack ?? "", entry.Pack ?? "", StringComparison.OrdinalIgnoreCase));
        My.Entries.Add(entry);
        SaveMy();
    }

    public void RemoveMy(GlossaryEntry entry)
    {
        My.Entries.Remove(entry);
        SaveMy();
    }

    /// <summary>整体替换“我和队友”的名字（所有术语包都生效）。</summary>
    public void SetPlayers(IEnumerable<GlossaryEntry> players)
    {
        var list = players.Where(PlayerNames.IsPerson).ToList();
        My.Entries.RemoveAll(PlayerNames.IsPerson);
        My.Entries.AddRange(list);
        SaveMy();
    }

    // ---------- 导入 / 导出 ----------

    /// <summary>导入一个术语包文件。和内置包同 id 时改成“id-custom”，不覆盖内置包。返回导入后的包。</summary>
    public TermPack Import(string file)
    {
        var p = JsonSerializer.Deserialize<TermPack>(File.ReadAllText(file), AppConfig.JsonOptions)
            ?? throw new InvalidDataException(T("不是有效的术语包文件"));
        if (p.Entries.Count == 0) throw new InvalidDataException(T("术语包里没有词条"));
        if (string.IsNullOrWhiteSpace(p.Id)) p.Id = Path.GetFileNameWithoutExtension(file);
        p.Id = new string(p.Id.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-').ToArray());
        if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
        if (Find(p.Id) is { BuiltIn: true })
        {
            p.Id += "-custom";
            p.Name += "（导入）";
        }
        Directory.CreateDirectory(UserPacksDirectory);
        SafeFile.WriteAllText(Path.Combine(UserPacksDirectory, p.Id + ".json"), JsonSerializer.Serialize(p, AppConfig.JsonOptions), backup: false);
        _packs[p.Id] = p;
        return p;
    }

    /// <summary>导出当前包合并后的结果（含我的术语），可以直接作为术语包分享或再导入。</summary>
    public void ExportMerged(string file)
    {
        var g = Current;
        var p = new TermPack
        {
            Id = g.PackId + "-mine",
            Name = g.PackName + "（含我的术语）",
            Version = DateTime.Now.ToString("yyyy.MM.dd"),
            GameZh = g.GameZh,
            GameEn = g.GameEn,
            Processes = Find(g.PackId)?.Processes?.ToList(),
            // 导出的术语包是拿去分享的，不带队友和自己的名字
            Entries = g.Entries.Where(e => !PlayerNames.IsPerson(e)).Select(e => { var c = e.Clone(); c.Pack = null; c.Disabled = false; return c; }).ToList(),
            Callouts = new Dictionary<string, string>(g.Callouts),
            CalloutNames = g.CalloutNames.Count == 0 ? null : g.CalloutNames.ToDictionary(p => p.Key, p => new Dictionary<string, string>(p.Value)),
        };
        File.WriteAllText(file, JsonSerializer.Serialize(p, AppConfig.JsonOptions));
    }

    public void ExportMy(string file) => File.WriteAllText(file, JsonSerializer.Serialize(My, AppConfig.JsonOptions));

    // ---------- 从 1.0.2 迁移 ----------

    /// <summary>
    /// 旧版只有一个 glossary.json（首次启动从默认表复制）。和 1.0.2 的默认表逐条比较：
    /// 用户新增或改过的词条迁到我的术语，删掉的默认词条记成屏蔽。完全没改过就什么都不迁。旧文件改名为 .bak。
    /// 返回迁移的条数；没有旧文件返回 -1。
    /// </summary>
    public int MigrateLegacy(string legacyPath)
    {
        if (!File.Exists(legacyPath)) return -1;
        var old = Glossary.Load(legacyPath).Entries;
        var def = LoadLegacyDefault();
        int n = 0;
        foreach (var e in old)
        {
            var d = def.FirstOrDefault(x => x.SameTerm(e));
            if (d != null && Same(d, e)) continue;
            My.Entries.RemoveAll(m => m.SameTerm(e));
            My.Entries.Add(e.Clone());
            n++;
        }
        foreach (var d in def.Where(d => !old.Any(e => e.SameTerm(d))))
        {
            var c = d.Clone();
            c.Disabled = true;
            My.Entries.Add(c);
            n++;
        }
        if (n > 0) SaveMy();
        try { File.Move(legacyPath, legacyPath + ".bak", overwrite: true); } catch (Exception ex) { Log.Warn("旧术语表改名失败：" + ex.Message); }
        Log.Info($"旧术语表已迁移：{n} 条改动转为“我的术语”");
        return n;

        static bool Same(GlossaryEntry a, GlossaryEntry b)
            => JsonSerializer.Serialize(a, AppConfig.JsonOptions) == JsonSerializer.Serialize(b, AppConfig.JsonOptions);
    }

    internal static List<GlossaryEntry> LoadLegacyDefault()
    {
        var asm = typeof(TermStore).Assembly;
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith("legacy-glossary-1.0.2.json"));
        using var s = asm.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<Glossary>(s, AppConfig.JsonOptions)?.Entries ?? new();
    }
}
