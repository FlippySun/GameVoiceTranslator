using System.Globalization;
using GVT.Core.Aliyun;
using System.Text;
using GVT.Core.Config;

namespace GVT.Core.Pipeline;

public static class Log
{
    private static readonly object Lock = new();
    private static string? _file;

    public static event Action<string>? Line;

    /// <summary>本次运行正在写的日志文件（还没写过日志时为空）。</summary>
    public static string? CurrentFile { get { lock (Lock) return _file; } }

    public static string LogDirectory
    {
        get
        {
            var d = Path.Combine(AppConfig.ConfigDirectory, "logs");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}";
        lock (Lock)
        {
            _file ??= Path.Combine(LogDirectory, $"app-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            try { File.AppendAllText(_file, line + Environment.NewLine); } catch { }
        }
        Line?.Invoke(line);
    }
}

public static class TextUtil
{
    public static bool IsCjk(char c) => c >= 0x4E00 && c <= 0x9FFF || c >= 0x3400 && c <= 0x4DBF;

    /// <summary>词与词之间不空格的字（汉字、假名）：比较时一个字算一个。</summary>
    public static bool IsUnspaced(char c) => IsCjk(c) || c >= 0x3041 && c <= 0x30FF;

    /// <summary>字母类字符里汉字的占比（忽略空格标点数字）。</summary>
    public static double CjkRatio(string s)
    {
        int cjk = 0, letters = 0;
        foreach (var c in s)
        {
            if (IsCjk(c)) { cjk++; letters++; }
            else if (char.IsLetter(c)) letters++;
        }
        // 英文按“词”算更公平：大约 4 个字母折一个汉字
        int latin = letters - cjk;
        double weighted = cjk + latin / 4.0;
        return weighted <= 0 ? 0 : cjk / weighted;
    }

    /// <summary>比较相似度用的词：按空格和标点分词；汉字、假名之间没有空格，按单个字算。</summary>
    public static string[] Tokens(string s)
    {
        var words = s.ToLowerInvariant()
            .Split(new[] { ' ', ',', '.', '!', '?', ';', ':', '"', '\'', '-', '…', '，', '。', '！', '？', '、', '；', '：', '　' }, StringSplitOptions.RemoveEmptyEntries);
        if (!words.Any(w => w.Any(IsUnspaced))) return words;
        var tokens = new List<string>();
        foreach (var w in words)
        {
            int start = 0;
            for (int i = 0; i < w.Length; i++)
            {
                if (!IsUnspaced(w[i])) continue;
                if (i > start) tokens.Add(w[start..i]);
                tokens.Add(w[i].ToString());
                start = i + 1;
            }
            if (start < w.Length) tokens.Add(w[start..]);
        }
        return tokens.ToArray();
    }

    public static double Jaccard(string a, string b)
    {
        var ta = Tokens(a).ToHashSet();
        var tb = Tokens(b).ToHashSet();
        if (ta.Count == 0 || tb.Count == 0) return 0;
        int inter = ta.Count(tb.Contains);
        return inter / (double)(ta.Count + tb.Count - inter);
    }

    /// <summary>CosyVoice 计费字符：汉字算 2，其他算 1。</summary>
    public static int TtsChars(string s) => s.Sum(c => IsCjk(c) ? 2 : 1);
}

/// <summary>
/// 回声防护：对方开外放时，我们发出的英文会被对方麦克风收回来。
/// 接收端识别出的英文如果和最近发出的英文高度相似，就丢弃。
/// </summary>
public sealed class EchoGuard(double threshold, int windowSeconds)
{
    private readonly object _lock = new();
    private readonly List<(DateTime At, string Text)> _recent = new();
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public void AddOutgoing(string text)
    {
        lock (_lock)
        {
            _recent.Add((Clock(), text));
            Prune();
        }
    }

    public bool IsEcho(string incoming)
    {
        lock (_lock)
        {
            Prune();
            return _recent.Any(r => TextUtil.Jaccard(r.Text, incoming) >= threshold);
        }
    }

    private void Prune()
    {
        var cutoff = Clock() - TimeSpan.FromSeconds(windowSeconds);
        _recent.RemoveAll(r => r.At < cutoff);
    }
}

public sealed class UsageMeter(BudgetConfig budget)
{
    private readonly object _lock = new();
    private readonly UsageAmount _amount = new();
    private Charge _asr, _translate, _speech;

    /// <summary>到达预算后用户点“再加一些继续”追加的额度。</summary>
    public double ExtraBudgetYuan { get; set; }
    public double BudgetYuan => budget.SessionBudgetYuan + ExtraBudgetYuan;

    public event Action? Changed;

    public double CostYuan { get { lock (_lock) return _amount.Total; } }

    public bool Unlimited => budget.SessionBudgetYuan <= 0;
    public bool OverBudget => !Unlimited && CostYuan >= BudgetYuan;

    /// <summary>记一次请求，按它用的模型的单价算钱。</summary>
    public void Add(Charge c)
    {
        lock (_lock)
        {
            _amount.Add(c.Kind, Pricing.Cost(c, budget));
            ref var sum = ref c.Kind == ServiceKind.Asr ? ref _asr : ref c.Kind == ServiceKind.Translate ? ref _translate : ref _speech;
            sum = new Charge(c.Kind, c.Model, sum.Seconds + c.Seconds, sum.InputTokens + c.InputTokens, sum.OutputTokens + c.OutputTokens, sum.Chars + c.Chars);
        }
        Changed?.Invoke();
    }

    public override string ToString()
    {
        lock (_lock)
            return string.Create(CultureInfo.InvariantCulture,
                $"估算 ¥{_amount.Total:F4} / 预算 ¥{BudgetYuan:F2}（识别 ¥{_amount.Asr:F4}：{_asr.Seconds:F0} 秒 + {_asr.InputTokens}/{_asr.OutputTokens} token，翻译 ¥{_amount.Translate:F4}：{_translate.InputTokens}/{_translate.OutputTokens} token，合成 ¥{_amount.Speech:F4}：{_speech.Chars} 字符、{_speech.InputTokens}/{_speech.OutputTokens} token）");
    }
}

/// <summary>
/// Speaker：这句是哪个队友（Text 是标签 A / B / C…）。
/// Holding：译音准备好了，正在“发出前等一下”（HoldMs 毫秒后开始播）；Playing：等待结束，开始播给队友（只在设了等待时出现）。
/// Raw：原声直接发给队友的一段（Text 是识别出的原话，没识别出来是“原声 N 秒”；Pending 表示还在识别）。
/// Heard：队友说的就是我要听的语言（设置里选了不翻译），只记录原话。
/// Draft：队友话还没说完时的草稿译文（Text 是稳定部分，Tail 是还可能变的部分），正式译文出来后被覆盖。
/// </summary>
public enum SubtitleKind { Partial, Source, Translation, Info, Dropped, Error, Speaker, Holding, Playing, Raw, Heard, Draft }

public sealed record SubtitleEvent(string Channel, long UtteranceId, SubtitleKind Kind, string Text, DateTime At)
{
    /// <summary>识别中间结果里还没确认、可能还会变的尾巴（Partial 用，界面淡色显示在 Text 后面）。</summary>
    public string Tail { get; init; } = "";
    /// <summary>
    /// 发出前还要等多久（毫秒）。Translation 上非 0 表示这句不会马上发出（先显示“即将发出”）；Holding 上是从此刻起的倒计时。
    /// </summary>
    public int HoldMs { get; init; }
    /// <summary>Translation 上：队友这句在找我（叫名字、问我、请我帮忙）。</summary>
    public bool AskedYou { get; init; }
    /// <summary>Raw 上：还在识别。</summary>
    public bool Pending { get; init; }
    /// <summary>Translation 上：这句从哪种语言翻到哪种（“ja&gt;zh”，队友说别的语言时和设置的不一样）。</summary>
    public string Languages { get; init; } = "";
}

public sealed class LatencyRecord
{
    public string Channel { get; init; } = "";
    public long Id { get; init; }
    public string Source { get; set; } = "";
    public string Translation { get; set; } = "";
    public double AudioSeconds { get; set; }
    public double? EndToAsrMs { get; set; }
    public double? EndToMtMs { get; set; }
    public double? EndToTtsFirstMs { get; set; }
    public double? EndToPlayMs { get; set; }
    public string Outcome { get; set; } = "";
    /// <summary>推测翻译：hit（用上了停顿时先翻的结果）/ miss（最终文字不同，重翻）/ 空（没推测）。</summary>
    public string Speculation { get; set; } = "";
    /// <summary>短报点快查：callout（报点表）/ term（术语）/ cache（本机快取）/ 空（走了翻译模型）。</summary>
    public string Quick { get; set; } = "";
    /// <summary>从队友真正停止说话（静音开始）到开始播报；比 EndToPlayMs 多算了判定一句结束的那段等待。</summary>
    public double? SpeechEndToPlayMs { get; set; }
    /// <summary>这句一共推测翻译了几次（花了几次额外的翻译调用）。</summary>
    public int Speculations { get; set; }
    /// <summary>原话语言&gt;目标语言（“zh&gt;en”）；旧记录是空的。</summary>
    public string Languages { get; set; } = "";

    // 新列只加在最后：旧版本和历史记录按列号读前面的列
    public const string CsvHeader = "time,channel,id,audio_s,end_to_asr_ms,end_to_mt_ms,end_to_tts_first_ms,end_to_play_ms,outcome,source,translation,speculation,quick,speech_end_to_play_ms,speculations,languages";

    public string ToCsv()
    {
        static string F(double? v) => v.HasValue ? v.Value.ToString("F0", CultureInfo.InvariantCulture) : "";
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        return string.Join(',', DateTime.Now.ToString("HH:mm:ss.fff"), Channel, Id,
            AudioSeconds.ToString("F2", CultureInfo.InvariantCulture),
            F(EndToAsrMs), F(EndToMtMs), F(EndToTtsFirstMs), F(EndToPlayMs), Outcome, Q(Source), Q(Translation),
            Speculation, Quick, F(SpeechEndToPlayMs), Speculations.ToString(CultureInfo.InvariantCulture), Languages);
    }

    public override string ToString()
    {
        static string F(double? v) => v.HasValue ? $"{v.Value:F0}" : "-";
        var extra = (Speculation != "" ? $" · 推测 {Speculation}" : "") + (Quick != "" ? $" · 快查 {Quick}" : "");
        return $"[{Channel}#{Id}] 识别 {F(EndToAsrMs)} / 翻译 {F(EndToMtMs)} / 合成首包 {F(EndToTtsFirstMs)} / 开播 {F(EndToPlayMs)} ms · {Outcome}{extra}";
    }
}

public sealed class LatencyCsv
{
    private readonly object _lock = new();
    private readonly string _path;

    public LatencyCsv(string? path = null)
    {
        _path = path ?? Path.Combine(Log.LogDirectory, $"latency-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        File.WriteAllText(_path, LatencyRecord.CsvHeader + Environment.NewLine, new UTF8Encoding(true));
    }

    public string FilePath => _path;

    public void Append(LatencyRecord r)
    {
        lock (_lock) File.AppendAllText(_path, r.ToCsv() + Environment.NewLine);
    }
}
