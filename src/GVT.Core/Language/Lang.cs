namespace GVT.Core.Language;

/// <summary>
/// 一种语言在整个软件里需要的东西。加一种语言：在 <see cref="Lang.All"/> 里加一条，
/// 写一份 <see cref="LanguageRules"/>（语气词、半截话这些规则），再补音色（VoiceCatalog）和界面文字。
/// </summary>
/// <param name="Code">zh / en / ja / ko / ru。识别、合成、设置文件里都用它。</param>
/// <param name="Name">中文里的叫法（中文 / 英文…），同时是界面多语言的 key。</param>
/// <param name="NativeName">这种语言自己怎么叫自己（选语言的下拉框用）。</param>
/// <param name="EnglishName">英文叫法：翻译提示词和部分合成接口用。</param>
/// <param name="LowConfidencePrefix">翻译没把握时播报前加的话。</param>
/// <param name="Sample">一句最短的招呼：开始前试用翻译和合成、试听时用。</param>
/// <param name="Short">对话卡片上“中 → EN”这类方向标记。</param>
public sealed record LanguageProfile(string Code, string Name, string NativeName, string EnglishName, string LowConfidencePrefix, string Sample, string Short, LanguageRules Rules);

public static class Lang
{
    public const string Zh = "zh", En = "en", Ja = "ja", Ko = "ko", Ru = "ru";

    public static IReadOnlyList<LanguageProfile> All { get; } =
    [
        new(Zh, "中文", "中文", "Chinese", "可能是，", "你好。", "中", new ChineseRules()),
        new(En, "英文", "English", "English", "Maybe, ", "Hello.", "EN", new EnglishRules()),
        new(Ja, "日文", "日本語", "Japanese", "たぶん、", "こんにちは。", "日", new JapaneseRules()),
        new(Ko, "韩文", "한국어", "Korean", "아마, ", "안녕하세요.", "한", new KoreanRules()),
        new(Ru, "俄文", "Русский", "Russian", "Кажется, ", "Привет.", "RU", new RussianRules()),
    ];

    public static bool IsSupported(string? code) => All.Any(p => p.Code == code);

    /// <summary>“zh&gt;en” → “中 → EN”；认不出返回空。</summary>
    public static string Route(string? languages)
        => languages?.Split('>') is [var from, var to] && IsSupported(from) && IsSupported(to) ? $"{Get(from).Short} → {Get(to).Short}" : "";

    /// <summary>语言档案；认不出的代码按英文处理。</summary>
    public static LanguageProfile Get(string? code) => All.FirstOrDefault(p => p.Code == code) ?? All[1];

    /// <summary>设置里的值：认不出的用 fallback。</summary>
    public static string Normalize(string? code, string fallback)
    {
        var c = FromAsr(code);
        return c ?? fallback;
    }

    /// <summary>识别服务返回的语种（zh / yue / en-US / ja…）对应到支持的语言；不支持的返回 null。</summary>
    public static string? FromAsr(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var c = language.Trim().ToLowerInvariant();
        int dash = c.IndexOfAny(['-', '_']);
        if (dash > 0) c = c[..dash];
        if (c is "yue" or "cmn") return Zh;
        return IsSupported(c) ? c : null;
    }
}
