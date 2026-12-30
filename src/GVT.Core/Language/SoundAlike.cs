using ToolGood.Words.Pinyin;

namespace GVT.Core.Language;

/// <summary>
/// 找出中文句子里和某个游戏词读音一样、字不一样的片段（秀颜↔嗅盐、附属↔负鼠）。
/// 只做提示：到底说的是哪个由翻译模型按整句决定，这里不改原文。
/// </summary>
public static class SoundAlike
{
    /// <summary>不带声调的拼音；前后鼻音（in/ing、en/eng）不分，很多人说话和识别都分不清。</summary>
    private static string[] Sounds(string text)
        => WordsHelper.GetPinyinList(text).Select(p =>
        {
            var s = p.ToLowerInvariant();
            return s.EndsWith("ing") || s.EndsWith("eng") ? s[..^1] : s;
        }).ToArray();

    private static bool IsChinese(string s) => s.Length >= 2 && s.All(LanguageText.IsHan);

    public static List<(string Heard, string Word)> Find(string text, IEnumerable<string> words)
    {
        var found = new List<(string, string)>();
        if (!text.Any(LanguageText.IsHan)) return found;
        var sounds = Sounds(text);
        if (sounds.Length != text.Length) return found; // 拼音和字对不上（生僻字、代理对）就不猜
        var list = words.Where(IsChinese).Distinct().ToList();
        foreach (var word in list)
        {
            if (text.Contains(word, StringComparison.Ordinal)) continue;
            var target = Sounds(word);
            if (target.Length != word.Length) continue;
            for (int i = 0; i + word.Length <= text.Length; i++)
            {
                var piece = text.Substring(i, word.Length);
                if (!IsChinese(piece) || list.Contains(piece) || !sounds.AsSpan(i, word.Length).SequenceEqual(target)) continue;
                found.Add((piece, word));
                break;
            }
        }
        return found;
    }
}
