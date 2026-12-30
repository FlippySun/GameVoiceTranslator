using GVT.Core.Pipeline;

namespace GVT.Core.Language;

/// <summary>按文字本身（汉字、假名、谚文、基里尔字母、拉丁字母）判断和切分。</summary>
public static class LanguageText
{
    public static bool IsHan(char c) => TextUtil.IsCjk(c);

    /// <summary>平假名、片假名（含长音符号，不含中点 ・ 这类标点）。</summary>
    public static bool IsKana(char c) => c is >= '\u3041' and <= '\u309F' or >= '\u30A1' and <= '\u30FA' or '\u30FC' or >= '\u30FD' and <= '\u30FF'
        or >= '\u31F0' and <= '\u31FF' or >= '\uFF66' and <= '\uFF9F';

    public static bool IsHangul(char c) => c is >= '\uAC00' and <= '\uD7A3' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F';

    /// <summary>汉字、假名、谚文：一个字算一个单位（这些文字里词与词之间常常没有空格）。</summary>
    public static bool IsEastAsian(char c) => IsHan(c) || IsKana(c) || IsHangul(c);

    /// <summary>基里尔字母（俄语）。</summary>
    public static bool IsCyrillic(char c) => c is >= '\u0400' and <= '\u052F';

    /// <summary>字母里基里尔字母的占比（忽略空格标点数字）。</summary>
    public static double CyrillicRatio(string s)
    {
        int letters = s.Count(char.IsLetter);
        return letters == 0 ? 0 : (double)s.Count(c => char.IsLetter(c) && IsCyrillic(c)) / letters;
    }

    public static bool HasCyrillic(string s) => s.Any(IsCyrillic);
    public static bool HasKana(string s) => s.Any(IsKana);
    public static bool HasHangul(string s) => s.Any(IsHangul);
    public static bool HasHan(string s) => s.Any(IsHan);
    public static bool HasEastAsian(string s) => s.Any(IsEastAsian);

    /// <summary>
    /// 只看文字猜语言：有谚文 = 韩语，有假名 = 日语，汉字为主 = 中文（也可能是只写了汉字的日语），基里尔字母为主 = 俄语，其余当英语。
    /// 识别服务给出了语种时以它为准，这个只在没有语种时用。
    /// </summary>
    public static string Guess(string text)
    {
        if (HasHangul(text)) return Lang.Ko;
        if (HasKana(text)) return Lang.Ja;
        if (TextUtil.CjkRatio(text) > 0.5) return Lang.Zh;
        return CyrillicRatio(text) > 0.5 ? Lang.Ru : Lang.En;
    }
}
