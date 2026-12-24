using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Language;

namespace GVT.Core.Pipeline;

/// <summary>
/// 短报点快查（接收方向）：很短、很常见的一句（left / behind you / one shot）不调用翻译模型，
/// 按顺序查：① 术语包的报点表 ② 整句正好是一个术语 ③ 本机快取（以前由模型翻过、连续两次结果相同的短句）。
/// 命中就直接得到确定的译文，省掉一次几百毫秒的模型调用。按 Direction（队友语言 → 我听的语言）查。
/// </summary>
public sealed class QuickTranslations
{
    /// <summary>快查只管这么多个词以内的句子。</summary>
    public const int MaxWords = 3;
    /// <summary>中日韩文字（词之间常常不加空格）按字数算。</summary>
    public const int MaxEastAsianChars = 6;

    private readonly Glossary _glossary;
    private readonly TranslationCache? _cache;

    public QuickTranslations(Glossary glossary, TranslationCache? cache)
    {
        _glossary = glossary;
        _cache = cache;
    }

    public TranslationCache? Cache => _cache;

    /// <summary>查哪个方向。</summary>
    public Direction Direction { get; init; } = Direction.EnToZh;

    private static readonly HashSet<string> LeadingFillers = new(StringComparer.Ordinal)
        { "uh", "uhh", "um", "umm", "er", "erm", "oh", "yo", "hey", "ah", "okay", "ok" };
    private static readonly HashSet<string> TrailingFillers = new(StringComparer.Ordinal)
        { "bro", "guys", "man", "dude", "boys" };

    /// <summary>
    /// 归一化：小写、去标点（问号保留，“down?” 和 “down” 意思不同）、合并空格、去掉开头的语气词（uh / yo / okay）和结尾的称呼（bro / guys）。
    /// 去掉以后什么都不剩就保留原样（单独一个 “okay” 不能变成空串）。
    /// </summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '\'') sb.Append(ch);
            else if (ch == '’') sb.Append('\'');
            else if (ch is '?' or '？') sb.Append(" ?");
            else sb.Append(' ');
        }
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var trimmed = words.ToList();
        while (trimmed.Count > 1 && LeadingFillers.Contains(trimmed[0])) trimmed.RemoveAt(0);
        while (trimmed.Count > 1 && TrailingFillers.Contains(trimmed[^1] == "?" && trimmed.Count > 2 ? trimmed[^2] : trimmed[^1]))
            trimmed.RemoveAt(trimmed[^1] == "?" ? trimmed.Count - 2 : trimmed.Count - 1);
        // 连说两遍（“left left”、“push push push”）当一遍
        var dedup = new List<string>();
        foreach (var w in trimmed) if (dedup.Count == 0 || dedup[^1] != w) dedup.Add(w);
        return string.Join(' ', dedup.Count > 0 ? dedup : words);
    }

    public static int WordCount(string normalized) => normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w != "?");

    /// <summary>适合快查和收录快取的句子：归一化后有内容、不超过 MaxWords 个词。</summary>
    public static bool IsShort(string normalized) => normalized.Length > 0 && WordCount(normalized) <= MaxWords
        && normalized.Count(LanguageText.IsEastAsian) <= MaxEastAsianChars;

    /// <summary>查一句。How：callout（报点表）/ term（术语）/ cache（本机快取）。</summary>
    public bool TryLookup(string source, out string target, out string how)
    {
        target = how = "";
        var key = Normalize(source);
        if (!IsShort(key)) return false;

        if (_glossary.CalloutsFor(Direction).TryGetValue(key, out var c) && c.Length > 0) { (target, how) = (c, "callout"); return true; }

        // 整句正好是一个术语（不含问号：“contract?” 是在问，交给模型）
        if (!key.Contains('?'))
            foreach (var (src, tgt) in _glossary.TermsFor(Direction))
                if (string.Equals(Normalize(src), key, StringComparison.Ordinal) && tgt.Length > 0) { (target, how) = (tgt, "term"); return true; }

        if (_cache != null && _cache.TryGet(key, Scope, out var cached)) { (target, how) = (cached, "cache"); return true; }
        return false;
    }

    /// <summary>模型翻完一句后告诉快取（只收短句、有把握的结果）。</summary>
    public void Observe(string source, string translation, TranslationConfidence confidence)
    {
        if (_cache == null || confidence != TranslationConfidence.High || string.IsNullOrWhiteSpace(translation)) return;
        var key = Normalize(source);
        if (!IsShort(key)) return;
        _cache.Observe(key, translation.Trim(), Scope);
    }

    /// <summary>用户在卡片上说这句翻错了：快取里删掉。</summary>
    public void Forget(string source) => _cache?.Remove(Normalize(source));

    /// <summary>快取的适用范围：术语或翻译方向变了，以前翻的短句就不对了（英译中沿用原来的写法，老快取照样能用）。</summary>
    private string Scope => Direction == Direction.EnToZh ? _glossary.Signature : _glossary.Signature + "|" + Direction;
}

/// <summary>
/// 本机译文快取：以前由翻译模型翻过的短句（英 → 中）。同一句连续两次翻成同样的中文才算数（Confirmed），
/// 避免把一次偶然的误译固定下来。术语（Scope）或提示词（Fingerprint）变了就整个作废。最多 MaxEntries 条，满了丢最久没用的。
/// </summary>
public sealed class TranslationCache
{
    public const int MaxEntries = 2000;
    public const int ConfirmAfter = 2;

    private sealed class Entry
    {
        public string Target { get; set; } = "";
        public int Count { get; set; }
        public string Scope { get; set; } = "";
        public DateTime LastUsed { get; set; }
    }

    private sealed class FileData
    {
        public string Fingerprint { get; set; } = "";
        public Dictionary<string, Entry> Entries { get; set; } = new();
    }

    private readonly object _lock = new();
    private readonly string? _path;
    private readonly string _fingerprint;
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private int _dirty;

    /// <param name="path">保存位置；null = 只在内存里（测试用）。</param>
    /// <param name="fingerprint">翻译提示词指纹（QwenTranslator.PromptFingerprint）：变了就清空。</param>
    public TranslationCache(string? path, string fingerprint)
    {
        _path = path;
        _fingerprint = fingerprint;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(path));
            if (data != null && data.Fingerprint == fingerprint) _entries = new(data.Entries, StringComparer.Ordinal);
        }
        catch (Exception ex) { Log.Warn("读取译文快取失败，重新开始：" + ex.Message); }
    }

    public int Count { get { lock (_lock) return _entries.Count; } }

    public bool TryGet(string key, string scope, out string target)
    {
        lock (_lock)
        {
            target = "";
            if (!_entries.TryGetValue(key, out var e) || e.Scope != scope || e.Count < ConfirmAfter) return false;
            e.LastUsed = DateTime.UtcNow;
            target = e.Target;
            return true;
        }
    }

    public void Observe(string key, string target, string scope)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var e) && e.Scope == scope && e.Target == target) e.Count++;
            else _entries[key] = e = new Entry { Target = target, Count = 1, Scope = scope };
            e.LastUsed = DateTime.UtcNow;
            if (_entries.Count > MaxEntries)
                foreach (var old in _entries.OrderBy(p => p.Value.LastUsed).Take(_entries.Count - MaxEntries).Select(p => p.Key).ToList())
                    _entries.Remove(old);
            _dirty = 1;
        }
    }

    public void Remove(string key)
    {
        lock (_lock) { if (_entries.Remove(key)) _dirty = 1; }
    }

    public void Clear()
    {
        lock (_lock) { _entries.Clear(); _dirty = 1; }
    }

    /// <summary>没在翻译时（快取不在内存里）直接从文件里删掉一句。</summary>
    public static void ForgetInFile(string path, string key)
    {
        if (!File.Exists(path)) return;
        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(path));
            if (data == null) return;
            var cache = new TranslationCache(path, data.Fingerprint);
            cache.Remove(key);
            cache.Save();
        }
        catch (Exception ex) { Log.Warn("修改译文快取失败：" + ex.Message); }
    }

    /// <summary>有改动时写盘（停止翻译时调用）。</summary>
    public void Save()
    {
        if (_path == null || Interlocked.Exchange(ref _dirty, 0) == 0) return;
        string json;
        lock (_lock) json = JsonSerializer.Serialize(new FileData { Fingerprint = _fingerprint, Entries = new(_entries) });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("保存译文快取失败：" + ex.Message); }
    }
}

/// <summary>
/// 短句译音缓存（内存）：同一局里同样的报点（同一个音色、语速）再出现时直接播上次合成好的声音，省掉合成首包。
/// </summary>
public sealed class SpeechClipCache(int capacity = 200)
{
    /// <summary>只缓存这么短的中文（报点一般三五个字）。</summary>
    public const int MaxChars = 10;

    private readonly object _lock = new();
    private readonly Dictionary<string, (List<float[]> Pcm, long Used)> _clips = new(StringComparer.Ordinal);
    private long _clock;

    public static string Key(TtsVoice voice, string text) => $"{voice.Model}|{voice.Voice}|{voice.Rate:F2}|{voice.Instruction}|{text}" + (voice.Volume == 50 ? "" : $"|v{voice.Volume}");

    public bool TryGet(string key, out List<float[]> pcm)
    {
        lock (_lock)
        {
            if (_clips.TryGetValue(key, out var c)) { _clips[key] = (c.Pcm, ++_clock); pcm = c.Pcm; return true; }
            pcm = null!;
            return false;
        }
    }

    public void Put(string key, List<float[]> pcm)
    {
        if (pcm.Count == 0) return;
        lock (_lock)
        {
            _clips[key] = (pcm, ++_clock);
            if (_clips.Count > capacity) _clips.Remove(_clips.MinBy(p => p.Value.Used).Key);
        }
    }

    public static bool Cacheable(string text) => text.Length > 0 && text.Length <= MaxChars;
}
