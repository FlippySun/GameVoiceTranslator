using System.Text.RegularExpressions;

namespace GVT.Core.Pipeline;

/// <summary>
/// 队友这句话是不是在找我：叫了我的名字、对我（或大家）提问、请人帮忙。只看英文原文，用固定规则判断，
/// 不问翻译模型（不影响翻译准确率，也不多花钱、不拖慢）。宁可少提醒，口头禅和常见反问不算。
/// </summary>
public static partial class AddressedToMe
{
    /// <summary>不是在问我的固定说法，先抠掉再判断。</summary>
    [GeneratedRegex(@"\b(you know what i mean|you know what i'm saying|you know what|you know|y'know|know what i mean|are you kidding( me)?|you gotta be kidding( me)?|you kidding( me)?|are you serious|you serious|are you fucking (kidding|serious)( me)?|are you for real|what the (hell|heck|fuck)|how (dare|could) you|who do you think you are|did you (just )?(see|hear) that|you (see|hear) that|thank you|thanks to you|see you|love you|miss you|fuck you|screw you|bless you|you're welcome|mind you|believe it or not|give me a (sec|second|minute|moment))\b")]
    private static partial Regex Filler();

    /// <summary>尾句附加问（“…, isn't it?”）多半只是感叹，不算提问。</summary>
    [GeneratedRegex(@",\s*((isn't|is) (it|he|she|that)|(aren't|are) they|don't (you|they)|doesn't (it|he|she)|didn't (you|it|he)|innit|okay|ok)\b[^?]*\?")]
    private static partial Regex Tag();

    /// <summary>问句里出现这些，说明问的是我或大家：第二人称、谁都行、“咱们要不要…”、句尾叫大家、开头问“有没有”。</summary>
    [GeneratedRegex(@"\b(you|your|you're|you've|u|ya|y'all|anyone|anybody|someone|somebody)\b|\b(do|should|shall) we\b|(?<!~\s*),\s*(guys|boys|lads|bro|brother|man|dude|mate)\s*\?|^\s*(got )?any\b")]
    private static partial Regex Asking();

    /// <summary>请人做事（不一定带问号）。</summary>
    [GeneratedRegex(@"\b((can|could|will|would) (you|u|ya|somebody|someone|anybody|anyone)\b(?! believe)|can i (get|have|borrow)\b|(?<!\b(have|having|has|had|get|got) )(somebody|someone|anybody|anyone) (help|revive|res|rez|pick|give|drop|buy|cover|come)\b|(?<!\b(have|has|had|got|get) (somebody|someone|anybody|anyone|him|her) to )(help|revive|res|rez) me\b|pick me up\b|(give|drop|buy) me (a|an|the|some|your|that|my)\b|(cover|follow|wait for) me\b|come (help|get|res|revive) me\b|i need (help|a revive|a res|a buy|a plate|some plates|plates|armor|ammo|some ammo)\b)")]
    private static partial Regex Request();

    [GeneratedRegex(@"[^.?!]+[.?!]*")]
    private static partial Regex Sentences();

    [GeneratedRegex(@"[a-z0-9]+(?:'[a-z]+)?")]
    private static partial Regex Words();

    public static bool Check(string english, IReadOnlyList<string>? myNames = null)
    {
        if (string.IsNullOrWhiteSpace(english)) return false;
        var text = english.ToLowerInvariant().Replace('’', '\'');
        if (myNames is { Count: > 0 } && NameIn(text, myNames)) return true;

        foreach (Match m in Sentences().Matches(text))
        {
            // 抠掉的地方留个记号：“what the heck, bro?” 剩下的 “, bro?” 不能当成在叫人
            var sentence = Filler().Replace(Tag().Replace(m.Value, "."), "~");
            if (Request().IsMatch(sentence)) return true;
            if (sentence.TrimEnd().EndsWith('?') && Asking().IsMatch(sentence)) return true;
        }
        return false;
    }

    /// <summary>识别结果里可能把游戏 ID 拆成几个词（FlippySun → flippy sun），连着的几个词拼起来比。</summary>
    private static bool NameIn(string lowerText, IReadOnlyList<string> names)
    {
        var words = Words().Matches(lowerText).Select(m => m.Value.Replace("'", "")).ToList();
        foreach (var name in names)
        {
            var key = new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (key.Length < 3) continue;
            for (int i = 0; i < words.Count; i++)
            {
                var joined = "";
                for (int j = i; j < words.Count && joined.Length < key.Length; j++) joined += words[j];
                // 名字后面带 's 也算（Flippy's down）
                if (joined == key || joined == key + "s") return true;
            }
        }
        return false;
    }
}
