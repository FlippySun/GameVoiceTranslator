namespace GVT.Core.Config;

/// <summary>
/// “我和队友”的名字：存成“我的术语”里的两个分类。翻译里保留游戏 ID、中文叫法当识别热词，
/// 我的名字还用来判断队友是不是在叫我。名字只留在本机：不进术语建议、反馈导出包和导出的术语包。
/// </summary>
public static class PlayerNames
{
    public const string MateCategory = "队友";
    public const string MeCategory = "我";

    public static bool IsPerson(GlossaryEntry e) => e.Category is MateCategory or MeCategory;

    /// <summary>
    /// 一个人 → 一条术语。“叫法”是我嘴里怎么叫他，可以有好几个（第一个当主叫法），没填就用 ID；简称是队友嘴里的叫法。
    /// </summary>
    /// <param name="language">叫法是哪种语言的（见 <see cref="NameLanguage"/>）。</param>
    /// <param name="previous">改之前的条目：别的语言的叫法照旧保留。</param>
    public static GlossaryEntry Create(string id, IReadOnlyList<string> names, IReadOnlyList<string> enAliases, bool me,
        string language = GVT.Core.Language.Lang.Zh, GlossaryEntry? previous = null)
    {
        id = id.Trim();
        var e = previous?.Clone() ?? new GlossaryEntry { Zh = id };
        // 原来没起中文叫法（用的就是 ID）：ID 改了跟着改
        if (previous != null && previous.Zh == previous.En) e.Zh = id;
        e.En = id;
        e.EnAliases = enAliases.ToList();
        e.Category = me ? MeCategory : MateCategory;
        e.KeepOriginal = true;
        e.Hotword = true;
        if (NameLanguage(language) == GVT.Core.Language.Lang.Zh)
        {
            e.Zh = names.Count > 0 ? names[0] : id;
            e.ZhAliases = names.Skip(1).ToList();
        }
        else e.SetNames(language, names.Count > 0 ? names[0] : "", names.Skip(1).ToList());
        return e;
    }

    /// <summary>名单里“叫法”这一栏用哪种语言：我说日语、韩语、俄语就用自己的；我说英语、队友说日韩俄语时用队友的；其余是中文叫法。</summary>
    public static string NameLanguage(string speak, string mate = GVT.Core.Language.Lang.En)
    {
        static bool Own(string l) => l is GVT.Core.Language.Lang.Ja or GVT.Core.Language.Lang.Ko or GVT.Core.Language.Lang.Ru;
        if (Own(speak)) return speak;
        return speak == GVT.Core.Language.Lang.En && Own(mate) ? mate : GVT.Core.Language.Lang.Zh;
    }

    /// <summary>队友叫我时可能说的名字：游戏 ID 和英文简称；队友说别的语言时，还有那种语言的叫法。</summary>
    public static List<string> Mine(IEnumerable<GlossaryEntry> entries, string teammateLanguage = GVT.Core.Language.Lang.En)
        => entries.Where(e => e.Category == MeCategory && !e.Disabled).SelectMany(e => Spoken(e, teammateLanguage)).Distinct().ToList();

    private static IEnumerable<string> Spoken(GlossaryEntry e, string lang)
    {
        var names = new[] { e.En }.Concat(e.EnAliases);
        if (lang != GVT.Core.Language.Lang.En) names = names.Concat(new[] { e.NameIn(lang) }).Concat(e.AliasesIn(lang));
        return names.Select(n => n.Trim()).Where(n => n.Length > 1);
    }
}
