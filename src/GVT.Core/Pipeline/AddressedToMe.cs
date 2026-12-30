using System.Text.RegularExpressions;
using GVT.Core.Language;

namespace GVT.Core.Pipeline;

/// <summary>
/// 队友这句话是不是在找我：叫了我的名字、对我（或大家）提问、请人帮忙。只看队友说的原话（中英日韩各一套固定规则），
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

    // 中日韩：请求直接算；提问要带上“你 / 有人吗”这类指向对方的说法
    [GeneratedRegex(@"帮我|帮一下|帮个忙|拉我|扶我|救我|给我|来救|来帮|过来一下|掩护我|等等我|等我一下")]
    private static partial Regex ChineseRequest();
    [GeneratedRegex(@"你知道(吗|吧)|你懂的|你说呢|谢谢你|我爱你|看到了吗|你看")]
    private static partial Regex ChineseFiller();
    [GeneratedRegex(@"你|有人|谁|有没有|兄弟们")]
    private static partial Regex ChineseAsking();

    [GeneratedRegex(@"助けて|たすけて|起こして|蘇生して|そせいして|ちょうだい|お願い|おねがい|カバーして|援護して|来てくれ|きてくれ|待ってくれ|ください|くれない[？?]|くれる[？?]")]
    private static partial Regex JapaneseRequest();
    [GeneratedRegex(@"持ってる|もってる|ある[？?]|ない[？?]|そっち|誰か|だれか|君|きみ|お前|おまえ|大丈夫|だいじょうぶ|みんな|いける[？?]")]
    private static partial Regex JapaneseAsking();

    [GeneratedRegex(@"살려|일으켜|도와줘|도와 줘|도와주|커버해|와줘|와 줘|주세요|줄래|줄 수|기다려 줘|기다려줘")]
    private static partial Regex KoreanRequest();
    [GeneratedRegex(@"너|니가|네가|누가|누구|혹시|있어[？?]|있냐|있니|괜찮|얘들아")]
    private static partial Regex KoreanAsking();

    [GeneratedRegex(@"\b(помоги|помогите|подними|поднимите|прикрой|прикройте|подожди|подождите|жди|идите сюда|иди сюда|дай|дайте|кинь|киньте|скинь|скиньте|можешь|можете|сможешь|пожалуйста)\b")]
    private static partial Regex RussianRequest();
    [GeneratedRegex(@"\b(ты|тебя|тебе|вы|вас|вам|кто|у тебя|у вас|эй|ребят|ребята|пацаны|народ)\b")]
    private static partial Regex RussianAsking();

    [GeneratedRegex(@"[^.?!。？！]+[.?!。？！]*")]
    private static partial Regex AnySentences();

    public static bool Check(string said, IReadOnlyList<string>? myNames = null)
    {
        if (string.IsNullOrWhiteSpace(said)) return false;
        var text = said.ToLowerInvariant().Replace('’', '\'');
        if (myNames is { Count: > 0 } && NameIn(text, myNames)) return true;

        var lang = LanguageText.Guess(said);
        if (lang != Lang.En) return AsksEastAsian(text, lang);
        foreach (Match m in Sentences().Matches(text))
        {
            // 抠掉的地方留个记号：“what the heck, bro?” 剩下的 “, bro?” 不能当成在叫人
            var sentence = Filler().Replace(Tag().Replace(m.Value, "."), "~");
            if (Request().IsMatch(sentence)) return true;
            if (sentence.TrimEnd().EndsWith('?') && Asking().IsMatch(sentence)) return true;
        }
        return false;
    }

    private static bool AsksEastAsian(string text, string lang)
    {
        var (request, asking) = lang switch
        {
            Lang.Zh => (ChineseRequest(), ChineseAsking()),
            Lang.Ja => (JapaneseRequest(), JapaneseAsking()),
            Lang.Ru => (RussianRequest(), RussianAsking()),
            _ => (KoreanRequest(), KoreanAsking()),
        };
        foreach (Match m in AnySentences().Matches(text))
        {
            var sentence = lang == Lang.Zh ? ChineseFiller().Replace(m.Value, "~") : m.Value;
            if (request.IsMatch(sentence)) return true;
            var t = sentence.TrimEnd();
            bool question = t.EndsWith('?') || t.EndsWith('？') || lang == Lang.Zh && (t.TrimEnd('。').EndsWith('吗') || t.TrimEnd('。').EndsWith('呢'));
            if (question && asking.IsMatch(sentence)) return true;
        }
        return false;
    }

    /// <summary>识别结果里可能把游戏 ID 拆成几个词（NightOwl → night owl），连着的几个词拼起来比。</summary>
    private static bool NameIn(string lowerText, IReadOnlyList<string> names)
    {
        var words = Words().Matches(lowerText).Select(m => m.Value.Replace("'", "")).ToList();
        foreach (var name in names)
        {
            var key = new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            // 中日韩的叫法（老王、たなか）按原文包含判断，两个字就够
            if (LanguageText.HasEastAsian(key))
            {
                if (key.Length >= 2 && lowerText.Contains(key, StringComparison.Ordinal)) return true;
                continue;
            }
            if (key.Length < 3) continue;
            for (int i = 0; i < words.Count; i++)
            {
                var joined = "";
                for (int j = i; j < words.Count && joined.Length < key.Length; j++) joined += words[j];
                // 名字后面带 's 也算（Owl's down）
                if (joined == key || joined == key + "s") return true;
            }
        }
        return false;
    }
}
