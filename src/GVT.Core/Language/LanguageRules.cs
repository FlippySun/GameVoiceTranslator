using System.Text.RegularExpressions;
using GVT.Core.Pipeline;

namespace GVT.Core.Language;

/// <summary>
/// 一种语言里“值不值得翻、说完没有”的判断。输入是识别出的原话（这种语言的）。
/// 宁可漏掉过滤，也不要把有内容的话当语气词吞掉。
/// </summary>
public abstract class LanguageRules
{
    /// <summary>只是附和的话（yeah / 好的 / うん / 네）或不成句的单个词：只显示字幕，不播报。keepSingleWords：单独说也要播的游戏词。</summary>
    public abstract bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords);

    /// <summary>停在半截（英文以 the / to 结尾，日语以 を / が 结尾…）：等一下再断句，也先不推测翻译。</summary>
    public virtual bool EndsUnfinished(string text) => false;

    /// <summary>很短又停在半截的片段：单独翻出来没有意义。</summary>
    public virtual bool IsDanglingFragment(string text) => false;

    /// <summary>太短：翻译模型自评没把握时当作没听清。</summary>
    public abstract bool IsTooShortToGuess(string text);

    /// <summary>成句的一段（以句末标点结尾、内容够多）：边说边翻时可以单独发出去。</summary>
    public abstract bool IsCompleteSegment(string text);

    /// <summary>这段文字看起来就是这种语言。</summary>
    public abstract bool Matches(string text);

    /// <summary>内容量：英文数词，中日韩数字（去掉语气字）。</summary>
    public abstract int ContentLength(string text);

    /// <summary>够长、能说明这个人在说这种语言的句子（记住队友常说什么语言用）。</summary>
    public abstract bool IsClearSentence(string text);

    internal const string SentenceEnds = "。？！?!.…";

    protected static bool EndsWithSentenceMark(string text) => text.Length > 0 && SentenceEnds.Contains(text[^1]);

    /// <summary>整句去掉标点空格后（小写），用来和语气词表比。</summary>
    protected static string Bare(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>按标点和空格切开的每一段都在表里。</summary>
    protected static bool AllParts(string text, IReadOnlySet<string> words)
    {
        var parts = text.ToLowerInvariant().Split([' ', ',', '.', '!', '?', '，', '。', '！', '？', '…', '、', '~', '～'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(words.Contains);
    }
}

public sealed class EnglishRules : LanguageRules
{
    private static readonly HashSet<string> Backchannel = new(StringComparer.OrdinalIgnoreCase)
    {
        "yeah", "yea", "ya", "yep", "yup", "yes", "yeh", "ok", "okay", "alright", "right", "sure", "cool", "nice", "good", "great",
        "awesome", "perfect", "excellent", "sweet", "thanks", "thank", "you", "sir", "no", "nope", "nah", "oh", "ah", "well", "so",
        "but", "the", "and", "a", "um", "uh", "em", "er", "hmm", "mm", "wow", "what", "huh", "haha", "lol", "bro", "dude", "man",
        "damn", "gg", "exactly", "true", "copy", "that", "roger", "got", "it", "my", "god", "gosh", "lets", "let's", "go", "hey",
        "hi", "hello", "yo", "hell", "jesus", "okay.", "mhm", "uhh", "ohh", "hmm.", "is", "this", "thing",
    };

    /// <summary>单个词时只有这些战术词才值得播报（其余单词多半是半截话或听错）。</summary>
    private static readonly HashSet<string> Tactical = new(StringComparer.OrdinalIgnoreCase)
    {
        "behind", "left", "right", "front", "back", "up", "down", "upstairs", "downstairs", "roof", "rooftop", "sniper", "snipers",
        "enemy", "enemies", "contact", "reloading", "reload", "cracked", "help", "revive", "wait", "stop", "go", "push", "pushing",
        "run", "hold", "cover", "here", "there", "north", "south", "east", "west", "grenade", "nade", "uav", "chopper", "helicopter",
        "exfil", "extract", "plates", "ammo", "medic", "car", "truck", "boat", "gas", "mine", "mines", "trap", "careful", "watch",
        "moving", "coming", "rushing", "flank", "flanking", "hurry", "fall", "retreat", "downed", "dead", "two", "three", "four",
        "five", "drone", "bomb", "boss", "juggernaut", "hostile", "hostiles", "friendly", "friendlies", "don't", "shoot",
    };

    private static readonly HashSet<string> QuestionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "what's", "where", "where's", "who", "who's", "how", "why", "when", "which", "you", "is", "are", "do", "did",
        "can", "have", "got", "any", "it",
    };

    // you / so 结尾基本是完整的句子（I got you / I think so），不算停在半截
    private static readonly HashSet<string> FunctionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "of", "for", "to", "with", "and", "or", "but", "on", "in", "at", "from", "into", "about", "by",
        "my", "your", "his", "her", "their", "our", "its", "this", "that", "these", "those", "some", "any", "is", "are",
        "was", "were", "be", "i", "i'm", "we", "he", "she", "they", "it's", "there's", "if", "because",
        "cause", "'cause", "like", "than", "then", "gonna", "wanna", "gotta", "can", "can't", "will", "would", "should",
    };

    /// <summary>以虚词结尾但本身是完整说法的：come on / hold on / I'm in / I can / got that / look at this。</summary>
    private static readonly HashSet<string> CompleteEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "come on", "hold on", "hang on", "go on", "move on", "carry on", "get on", "log on", "come in", "get in", "i'm in",
        "we're in", "you're in", "jump in", "log in", "sign in", "count me in", "stand by", "at this", "at that",
        "i can", "we can", "you can", "i can't", "we can't", "you can't", "i will", "we will", "i would", "i should", "we should", "you should",
    };

    private static readonly HashSet<string> TakesObject = new(StringComparer.OrdinalIgnoreCase)
    {
        "got", "get", "see", "saw", "do", "did", "like", "check", "take", "grab", "need", "want", "love", "hear", "heard", "said",
        "say", "kill", "use", "try", "buy", "have", "had", "open", "loot", "hold", "watch", "mean", "know", "knew", "remember", "ping",
    };

    private static int Words(string text) => Regex.Matches(text, @"[A-Za-z']+").Count;

    public override bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords)
    {
        var words = Regex.Matches(text.ToLowerInvariant(), @"[a-z']+").Select(m => m.Value).ToList();
        if (words.Count == 0) return false;
        // 问话（What is it? / You good? / Where is he?）要播；单独的 What? / Right? 和 Yeah, yeah? 还是附和
        var t = text.TrimEnd();
        if (words.Count >= 2 && (t.EndsWith('?') || t.EndsWith('？')) && words.Any(QuestionWords.Contains)) return false;
        // 单独一个 right 几乎都是“对/好”，不是方向（方向会说 go right / on the right）
        if (words.Count == 1)
            return words[0] == "right" || !(Tactical.Contains(words[0]) || (keepSingleWords?.Contains(words[0]) == true && !Backchannel.Contains(words[0])));
        // “go right”“yeah behind”之类含方向/战术词的不算语气词（“let's go”除外）
        return words.Count <= 4 && words.All(Backchannel.Contains) && !words.Any(w => w != "go" && Tactical.Contains(w));
    }

    public override bool EndsUnfinished(string text)
    {
        var m = Regex.Matches(text.ToLowerInvariant(), @"[a-z']+");
        if (m.Count == 0 || !FunctionWords.Contains(m[^1].Value)) return false;
        if (m.Count >= 2)
        {
            string last = m[^1].Value, prev = m[^2].Value;
            if (CompleteEndings.Contains(prev + " " + last)) return false;
            if (m.Count >= 3 && CompleteEndings.Contains(m[^3].Value + " " + prev + " " + last)) return false;
            // got that / check this：动词后面的 this / that 是宾语，不是没说完的从句
            if (last is "this" or "that" or "these" or "those" && TakesObject.Contains(prev)) return false;
        }
        return true;
    }

    /// <summary>三个词以内、停在半截的片段（going with / code of / stock up on）：单独翻出来没有意义，模型还会自己补全瞎编。</summary>
    public override bool IsDanglingFragment(string text)
    {
        var t = text.TrimEnd();
        if (t.EndsWith('?') || t.EndsWith('？') || t.EndsWith('!') || t.EndsWith('！')) return false;
        return Words(text) is > 0 and <= 3 && EndsUnfinished(text);
    }

    public override bool IsTooShortToGuess(string text) => Words(text) <= 2;

    public override bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        return EndsWithSentenceMark(text) && Words(text) >= 2 && !EndsUnfinished(text.TrimEnd(SentenceEnds.ToCharArray()));
    }

    public override bool Matches(string text) => LanguageText.CyrillicRatio(text) < 0.1
        && (!LanguageText.HasEastAsian(text) ? text.Any(char.IsLetter) : TextUtil.CjkRatio(text) < 0.1 && !LanguageText.HasKana(text) && !LanguageText.HasHangul(text));

    public override int ContentLength(string text) => Words(text);

    public override bool IsClearSentence(string text) => Words(text) >= 3;
}

public sealed class ChineseRules : LanguageRules
{
    internal const string Fillers = "嗯啊呃哦额唉哈呵嘿哎耶哇呀吧喔噢哟呦咳嘻诶欸";

    private static readonly HashSet<string> Acks = new(StringComparer.OrdinalIgnoreCase)
    {
        "好", "好的", "好好", "好吧", "好嘞", "好滴", "对", "对对", "对对对", "是", "是的", "行", "行行", "行吧", "嗯好", "嗯嗯",
        "可以", "可以的", "ok", "okay", "收到", "知道了", "哈哈", "哈哈哈", "谢谢", "没事",
    };

    /// <summary>去掉语气字后的汉字数（“呃，嘿嘿嘿” = 0，“对呀” = 1）。</summary>
    internal static int Meaningful(string text) => text.Count(c => TextUtil.IsCjk(c) && !Fillers.Contains(c));

    public override bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords)
        => LanguageText.HasHan(text) && AllParts(text, Acks);

    public override bool IsTooShortToGuess(string text) => text.Count(TextUtil.IsCjk) <= 3;

    public override bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        return EndsWithSentenceMark(text) && Meaningful(text) >= 2;
    }

    public override bool Matches(string text) => TextUtil.CjkRatio(text) > 0.6 && !LanguageText.HasKana(text);

    public override int ContentLength(string text) => Meaningful(text);

    public override bool IsClearSentence(string text) => Meaningful(text) >= 5;
}

public sealed class JapaneseRules : LanguageRules
{
    private static readonly HashSet<string> Acks = new(StringComparer.Ordinal)
    {
        "うん", "うんうん", "はい", "はいはい", "そう", "そうそう", "そうだね", "そうですね", "そっか", "なるほど", "ok", "オッケー", "おけ", "おっけー",
        "りょ", "りょうかい", "了解", "わかった", "いいね", "ありがと", "ありがとう", "ナイス", "まじ", "まじで", "へえ", "ね", "だね",
    };

    private const string Unfinished = "をがはへとや";

    private static string Core(string text) => text.Trim().TrimEnd(SentenceEnds.ToCharArray()).TrimEnd('、', ' ');

    public override bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords) => AllParts(text, Acks);

    public override bool EndsUnfinished(string text)
    {
        var t = Core(text);
        return t.Length > 1 && Unfinished.Contains(t[^1]);
    }

    public override bool IsTooShortToGuess(string text) => text.Count(LanguageText.IsEastAsian) <= 3;

    public override bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        return EndsWithSentenceMark(text) && ContentLength(text) >= 4 && !EndsUnfinished(text);
    }

    public override bool Matches(string text) => LanguageText.HasKana(text) && !LanguageText.HasHangul(text);

    public override int ContentLength(string text) => text.Count(LanguageText.IsEastAsian);

    public override bool IsClearSentence(string text) => ContentLength(text) >= 8;
}

public sealed class KoreanRules : LanguageRules
{
    private static readonly HashSet<string> Acks = new(StringComparer.Ordinal)
    {
        "응", "어", "어어", "네", "네네", "예", "그래", "그래그래", "맞아", "맞아맞아", "ok", "오케이", "오키", "ㅇㅋ", "ㅋㅋ", "ㅋㅋㅋ",
        "좋아", "고마워", "감사", "감사합니다", "알았어", "알겠어", "나이스", "그치", "아하",
    };

    // 韩语里只挑基本不会出现在句尾的助词；“이 / 은”之类常是词的一部分，不收
    private static readonly string[] Unfinished = ["을", "를", "에서", "하고", "이랑"];

    private static string Core(string text) => text.Trim().TrimEnd(SentenceEnds.ToCharArray()).TrimEnd(',', ' ');

    public override bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords) => AllParts(text, Acks);

    public override bool EndsUnfinished(string text)
    {
        var t = Core(text);
        return Unfinished.Any(u => t.Length > u.Length && t.EndsWith(u, StringComparison.Ordinal));
    }

    public override bool IsTooShortToGuess(string text) => text.Count(LanguageText.IsHangul) <= 3;

    public override bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        return EndsWithSentenceMark(text) && ContentLength(text) >= 3 && !EndsUnfinished(text);
    }

    public override bool Matches(string text)
    {
        int hangul = text.Count(LanguageText.IsHangul), other = text.Count(c => char.IsLetter(c) && !LanguageText.IsHangul(c));
        return hangul > 0 && hangul >= (hangul + other / 4.0) * 0.6;
    }

    public override int ContentLength(string text) => text.Count(LanguageText.IsHangul);

    public override bool IsClearSentence(string text) => ContentLength(text) >= 6;
}

public sealed class RussianRules : LanguageRules
{
    private static readonly HashSet<string> Acks = new(StringComparer.Ordinal)
    {
        "да", "дада", "нет", "неа", "ага", "угу", "ок", "окей", "ok", "хорошо", "ладно", "понял", "поняла", "понятно", "ясно", "принял",
        "спасибо", "пасиб", "норм", "нормально", "точно", "конечно", "супер", "отлично", "красава", "ну", "а", "э", "эм", "мм",
    };

    // 停在这些前置词、连词上基本是没说完
    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "в", "во", "на", "с", "со", "к", "ко", "у", "по", "за", "из", "от", "до", "для", "про", "под", "над", "при", "без",
        "и", "а", "но", "или", "что", "чтобы", "если", "потому", "когда", "пока", "как", "мой", "моя", "твой", "этот",
    };

    private static IReadOnlyList<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\d]+").Select(m => m.Value).ToList();

    public override bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords) => AllParts(text, Acks);

    public override bool EndsUnfinished(string text)
    {
        var words = Words(text);
        // “за” 单独出现在句尾也可能是“я за”（我赞成），两个词的不算
        return words.Count > 0 && FunctionWords.Contains(words[^1]) && !(words is ["я", "за"]);
    }

    public override bool IsDanglingFragment(string text)
    {
        var t = text.TrimEnd();
        if (t.EndsWith('?') || t.EndsWith('!')) return false;
        return Words(text).Count is > 0 and <= 3 && EndsUnfinished(text);
    }

    public override bool IsTooShortToGuess(string text) => Words(text).Count <= 2;

    public override bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        return EndsWithSentenceMark(text) && Words(text).Count >= 2 && !EndsUnfinished(text);
    }

    public override bool Matches(string text) => LanguageText.CyrillicRatio(text) >= 0.6;

    public override int ContentLength(string text) => Words(text).Count;

    public override bool IsClearSentence(string text) => Words(text).Count >= 3;
}
