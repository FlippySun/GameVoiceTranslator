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
    /// 一个人 → 一条术语。中文叫法可以有好几个（第一个当主叫法），没填就用 ID；英文简称是队友嘴里的叫法。
    /// </summary>
    public static GlossaryEntry Create(string id, IReadOnlyList<string> zhNames, IReadOnlyList<string> enAliases, bool me)
    {
        id = id.Trim();
        return new GlossaryEntry
        {
            En = id,
            Zh = zhNames.Count > 0 ? zhNames[0] : id,
            ZhAliases = zhNames.Skip(1).ToList(),
            EnAliases = enAliases.ToList(),
            Category = me ? MeCategory : MateCategory,
            KeepOriginal = true,
            Hotword = true,
        };
    }

    /// <summary>队友叫我时可能说的名字：游戏 ID 和英文简称。</summary>
    public static List<string> Mine(IEnumerable<GlossaryEntry> entries)
        => entries.Where(e => e.Category == MeCategory && !e.Disabled).SelectMany(Spoken).ToList();

    private static IEnumerable<string> Spoken(GlossaryEntry e)
        => new[] { e.En }.Concat(e.EnAliases).Select(n => n.Trim()).Where(n => n.Length > 1);
}
