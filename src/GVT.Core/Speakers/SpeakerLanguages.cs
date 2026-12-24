using GVT.Core.Language;

namespace GVT.Core.Speakers;

/// <summary>
/// 区分队友时记住谁常说队友主要语言以外的话（docs/research/receive-language.md）。指定语种的识别常把中文直接译成通顺的英文，
/// 光看两种读法分不出来，会把说中文的队友当成在说英文。
/// 只对“别的语言”这一边直接照办：说主要语言的队友仍逐句判断，记错了人也不会把一句正常的话直接当别的语言处理。
/// </summary>
internal sealed class SpeakerLanguages
{
    private readonly object _lock = new();
    private readonly Dictionary<(string Speaker, string Language), int> _heard = new();

    /// <summary>这个队友是不是常说 language（至少两句成句的，且不少于主要语言的两倍）。</summary>
    public bool Usually(string? speaker, string? language, string main)
    {
        if (speaker == null || language == null || language == main) return false;
        lock (_lock)
        {
            int n = _heard.GetValueOrDefault((speaker, language));
            return n >= 2 && n >= 2 * _heard.GetValueOrDefault((speaker, main));
        }
    }

    public bool SpeaksChinese(string? speaker) => Usually(speaker, Lang.Zh, Lang.En);

    /// <summary>一句话定下语种后记一笔。how 是 ResolveReceiveLanguageAsync 返回的规则名；主要语言只记自动判断确认的。</summary>
    public void Learn(string? speaker, string text, string? language, string how, string main = Lang.En)
    {
        if (speaker == null || how == "keep:判断失败") return;
        var heard = how == "auto-" + main ? main : Lang.FromAsr(language) is { } other && other != main ? other : null;
        // 成句才算数，一两个字的应答说明不了什么
        if (heard == null || !Lang.Get(heard).Rules.IsClearSentence(text)) return;
        lock (_lock) _heard[(speaker, heard)] = _heard.GetValueOrDefault((speaker, heard)) + 1;
    }
}
