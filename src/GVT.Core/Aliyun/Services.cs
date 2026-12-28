using GVT.Core.Config;

namespace GVT.Core.Aliyun;

/// <summary>一句话的流式识别会话。</summary>
/// <summary>一句话识别的参数。Model 为空时用配置里的 AsrModel。</summary>
public sealed record AsrRequest(string? LanguageHint, string? Context = null)
{
    public string? Model { get; init; }
    /// <summary>即时热词（词 → 权重 1~5）。只有 qwen-audio 系列识别支持，fun-asr 会忽略。</summary>
    public IReadOnlyDictionary<string, int>? Hotwords { get; init; }
    /// <summary>预编译热词列表 ID（fun-asr-realtime 用）。</summary>
    public string? VocabularyId { get; init; }
    /// <summary>让识别服务顺手去掉语气词、重复和改口（仅 qwen-audio-*-message）。</summary>
    public bool DisfluencyRemoval { get; init; }
    /// <summary>服务端断句的静音时长（毫秒，fun-asr-realtime 的 max_sentence_silence，200~6000）；空 = 用服务默认。边说边翻时调短，说完一个分句就能拿到终稿。</summary>
    public int? MaxSentenceSilenceMs { get; init; }
}

public interface IAsrSession : IAsyncDisposable
{
    event Action<string>? Partial;
    /// <summary>推入 16 kHz 单声道样本（任意线程）。</summary>
    void Push(ReadOnlySpan<float> samples16k);
    /// <summary>音频结束，等待最终文本。</summary>
    Task<string> FinishAsync(CancellationToken ct);
    void Abort();
    double AudioSeconds { get; }
    /// <summary>本句已推入的全部音频（识别超时后用它重试）。</summary>
    float[] CapturedAudio => [];
    /// <summary>识别模型判断出的语种（zh / en / ja …）；不提供语种的模型为 null。</summary>
    string? Language => null;
}


/// <summary>能在一句话还没结束（按键还按着）时就给出分句终稿的识别会话（fun-asr 的服务端断句）。边说边翻用。</summary>
public interface ISentenceAsr : IAsrSession
{
    /// <summary>一个分句的终稿（分句 id, 文字）。在识别连接的线程上触发。</summary>
    event Action<long, string>? SentenceFinal;
}

/// <summary>一句话的语音合成会话。创建时即开始预连接。</summary>
public interface ITtsSession : IAsyncDisposable
{
    int SampleRate { get; }
    /// <returns>计费字符数</returns>
    Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct);
    Task CancelAsync();
}

/// <summary>Blocked = 平台内容审核拦截了译文（多半是骂人的话）。</summary>
public enum TranslationConfidence { High, Low, Garbled, Blocked }

public sealed record TranslationResult(string Text, int InputTokens, int OutputTokens, TranslationConfidence Confidence = TranslationConfidence.High)
{
    /// <summary>说话人的情绪（语音合成的行内标签名，如 angry、excited）；平静或没判断时是空串。</summary>
    public string Emotion { get; init; } = "";
}

public interface ITranslator
{
    Task<TranslationResult> TranslateAsync(string text, Direction direction, IReadOnlyList<string> recentContext, CancellationToken ct);

    /// <summary>翻译的同时判断说话人的情绪（给译音用），结果在 <see cref="TranslationResult.Emotion"/>。</summary>
    Task<TranslationResult> TranslateWithToneAsync(string text, Direction direction, IReadOnlyList<string> recentContext, CancellationToken ct)
        => TranslateAsync(text, direction, recentContext, ct);

    /// <summary>
    /// 话还没说完时的草稿翻译（只显示在浮窗上）：要快，不追求完美。
    /// earlier 是同一句话前面已经译好、显示在屏幕上的部分（不要重复翻它）。
    /// </summary>
    Task<TranslationResult> DraftAsync(string partial, Direction direction, IReadOnlyList<string> recentContext, string earlier, CancellationToken ct)
        => TranslateAsync(partial, direction, recentContext, ct);

    /// <summary>
    /// 同一段队友语音被识别成了两种读法（自动判断语种得到中文，指定英文得到英文）：判断对方实际说的是不是英文。
    /// 默认认为是中文（保持原判断）。
    /// </summary>
    Task<bool> SpokeEnglishAsync(string chineseReading, string englishReading, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// 一般情况：自动判断读法是 autoLanguage、指定读法是 forcedLanguage，对方实际说的是不是指定的那种语言。
    /// 默认只处理“中文 / 英文”这一对，其余认为是指定的语言（队友主要说的语言）。
    /// </summary>
    Task<bool> SpokeForcedAsync(string autoReading, string autoLanguage, string forcedReading, string forcedLanguage, CancellationToken ct)
        => autoLanguage == "zh" && forcedLanguage == "en" ? SpokeEnglishAsync(autoReading, forcedReading, ct) : Task.FromResult(true);
}

public interface ISpeechServices
{
    /// <summary>每个请求结束时的用量（包括备用请求、重试、推测翻译这些最后没用上的，平台一样收费）。任意线程。</summary>
    event Action<Charge>? Charged { add { } remove { } }
    IAsrSession StartAsr(AsrRequest request);
    ITtsSession PrepareTts(TtsVoice voice);
    ITranslator Translator { get; }
    int TtsSampleRate { get; }
    /// <summary>预先建立 HTTPS 连接，避免第一句多等 TLS 握手。</summary>
    Task WarmUpAsync() => Task.CompletedTask;
    /// <summary>另开一条新连接试一下平台连不连得上：有任何回应都算通（返回 None），否则返回 Network 或 Timeout。</summary>
    Task<FailureKind> ProbeAsync(CancellationToken ct) => Task.FromResult(FailureKind.None);
    /// <summary>准备识别热词表，返回 vocabulary_id（失败或不支持返回 null）。</summary>
    Task<string?> EnsureVocabularyAsync(IReadOnlyDictionary<string, int> words, string lang) => Task.FromResult<string?>(null);
}

public sealed class DashScopeServices : ISpeechServices
{
    private readonly DashScopeConfig _cfg;
    private readonly string _apiKey;

    public ITranslator Translator { get; }
    public int TtsSampleRate => _cfg.TtsSampleRate;

    public DashScopeServices(DashScopeConfig cfg, string apiKey, Glossary glossary)
    {
        _cfg = cfg;
        _apiKey = apiKey;
        Translator = new QwenTranslator(cfg, apiKey, glossary) { OnCharge = OnCharge };
    }

    public event Action<Charge>? Charged;
    private void OnCharge(Charge c) => Charged?.Invoke(c);

    public IAsrSession StartAsr(AsrRequest request) => StartAsr(_cfg, _apiKey, request, OnCharge);

    /// <summary>按模型名选识别协议：qwen3-asr-flash-realtime / qwen3-asr-flash 各有自己的接口，其余（fun-asr、qwen-audio）走 inference WebSocket。</summary>
    public static IAsrSession StartAsr(DashScopeConfig cfg, string apiKey, AsrRequest request, Action<Charge>? onCharge = null)
    {
        var model = string.IsNullOrWhiteSpace(request.Model) ? cfg.AsrModel : request.Model!;
        var req = request with { Model = model };
        if (Qwen3AsrRealtimeSession.Handles(model)) return Qwen3AsrRealtimeSession.Start(cfg, apiKey, req, onCharge);
        if (Qwen3AsrFlashSession.Handles(model)) return new Qwen3AsrFlashSession(cfg, apiKey, req, onCharge);
        return FunAsrSession.Start(cfg, apiKey, req, onCharge);
    }

    public ITtsSession PrepareTts(TtsVoice voice) => Qwen3TtsSession.Handles(voice.Model)
        ? new Qwen3TtsSession(_cfg, _apiKey, voice, OnCharge)
        : CosyVoiceSession.Prepare(_cfg, _apiKey, voice, OnCharge);

    public Task WarmUpAsync() => ((QwenTranslator)Translator).WarmUpAsync();

    public async Task<FailureKind> ProbeAsync(CancellationToken ct)
    {
        // 每次都用新连接：断网后旧连接会一直挂着没反应，拿它试会误判
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        try
        {
            using var resp = await http.GetAsync(_cfg.CompatibleBaseUrl.TrimEnd('/') + "/models", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return FailureKind.None;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { return ServiceFailure.Classify(ex); }
    }

    public Task<string?> EnsureVocabularyAsync(IReadOnlyDictionary<string, int> words, string lang)
        => AsrVocabulary.EnsureAsync(_cfg, _apiKey, words, lang);
}
