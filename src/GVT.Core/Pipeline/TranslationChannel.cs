using System.Collections.Concurrent;
using System.Diagnostics;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Speakers;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Pipeline;

public sealed class ChannelOptions
{
    public string Name { get; init; } = "";
    public Direction Direction { get; init; }
    /// <summary>识别模型，空 = 用 DashScope.AsrModel。</summary>
    public string? AsrModel { get; init; }
    public string? AsrLanguageHint { get; init; }
    public string? AsrContext { get; set; }
    /// <summary>识别热词（词 → 权重）。</summary>
    public IReadOnlyDictionary<string, int>? AsrHotwords { get; init; }
    public bool AsrDisfluencyRemoval { get; init; }
    /// <summary>说话过程中显示用的识别模型（另开一路，只用来显示）；空 = 显示主识别的中间结果。</summary>
    public string? PreviewAsrModel { get; init; }
    /// <summary>显示用识别的即时热词。</summary>
    public IReadOnlyDictionary<string, int>? PreviewHotwords { get; set; }
    /// <summary>主识别出结果后，显示用识别这么久（毫秒）还没跟上就当它坏了，这句改回显示主识别的中间结果。</summary>
    public int PreviewStallMs { get; init; } = 3000;
    /// <summary>发出前等一下：译音准备好后再等这么久（毫秒）才播，留时间取消（0 = 不等）。</summary>
    public int HoldBeforeSendMs { get; init; }
    /// <summary>预编译热词表 ID（后台建好后填进来，下一句生效）。</summary>
    public string? AsrVocabularyId { get; set; }
    /// <summary>可在运行中替换（下一句生效）。</summary>
    public TtsVoice Tts { get; set; } = new("", "", 1.0, null, null);
    public int LeadInMs { get; init; }
    public float LeadInLevel { get; init; } = 0.01f;
    public bool FollowPan { get; init; }
    /// <summary>识别结果已经是目标语言（例如队友里有人说中文）时，只显示字幕、不播报。</summary>
    public bool SkipIfAlreadyTarget { get; init; }
    /// <summary>只是附和的语气词（yeah/okay/yep…）和不成句的单个词只显示字幕、不播报。</summary>
    public bool FilterBackchannel { get; init; }
    /// <summary>翻译模型自评“没把握”时，播报前加的前缀（如“可能是，”）。空 = 不加。</summary>
    public string LowConfidencePrefix { get; init; } = "";
    /// <summary>非空时把每句识别用的音频和识别结果保存到这个目录（调试用）。</summary>
    public string? SaveAudioDir { get; init; }
    /// <summary>备用请求的等待阈值（毫秒；0 = 不并行发备用，只在失败时重试一次），见 DashScopeConfig.AsrBackupAfterMs。</summary>
    public int AsrBackupAfterMs { get; init; } = 1200;
    public int MtBackupAfterMs { get; init; } = 1800;
    public int TtsBackupAfterMs { get; init; } = 1200;
    /// <summary>单独说出来也要播报的词（术语表里的游戏词，如 contract、chopper），小写。</summary>
    public IReadOnlySet<string>? KeepSingleWords { get; set; }
    /// <summary>识别不指定语种时，另开一路指定英文的识别，纠正把英文认成中文 / 别的语言的情况（接收方向，见 ResolveReceiveLanguageAsync）。</summary>
    public bool AsrEnglishCheck { get; init; }
    /// <summary>边说边翻：按住说话期间每识别出一个完整分句就先翻译播出（只对能给出分句终稿的识别有效，即 fun-asr）。</summary>
    public bool StreamSentences { get; init; }
    /// <summary>边说边翻时服务端断句的静音时长（毫秒）。</summary>
    public int StreamSentenceSilenceMs { get; init; } = 700;
    /// <summary>区分队友（接收方向）：判断每句是哪个队友，按队友选音色、分开翻译上下文。空 = 不区分。</summary>
    public SpeakerTracker? Speakers { get; init; }
    /// <summary>某个队友（标签，判断不了为 null）用哪个音色；空 = 都用 Tts。每句调用，设置改了下一句生效。</summary>
    public Func<string?, TtsVoice>? VoiceForSpeaker { get; set; }
    /// <summary>播报积压时后面的句子读快一点（接收方向）。可在运行中改，下一句生效。</summary>
    public bool CatchUp { get; set; }
    /// <summary>语气跟着你走（发送方向）：记着你平时说话多响多快；null = 不判断。</summary>
    public UrgencyMeter? Urgency { get; init; }
    /// <summary>喊得急的这句，英文读快一点、响一点。可在运行中改，下一句生效。</summary>
    public bool MatchTone { get; set; }
    /// <summary>队友这句（英文原文）是不是在找我；是的话播报前响一声。null = 不提醒。可在运行中改。</summary>
    public Func<string, bool>? AddressedToMe { get; set; }
    /// <summary>推测翻译：停顿时（SpeechPaused）先用识别中间结果翻译，最终结果相同就直接用。</summary>
    public bool Speculate { get; init; }
    /// <summary>一句话最多推测几次。</summary>
    public int MaxSpeculations { get; init; } = 2;
    /// <summary>短报点快查（英译中）；null = 不用。</summary>
    public QuickTranslations? Quick { get; init; }
    /// <summary>快查命中的短句，同一局里再出现时复用合成好的声音；null = 不缓存。</summary>
    public SpeechClipCache? ClipCache { get; init; }
}

public enum ChannelStage { Off, Idle, Listening, Processing, Speaking, Error }

/// <summary>
/// 单个翻译方向：一句话 = 识别 → 翻译 → 合成 → 按顺序播放。
/// 取消靠 epoch：Cancel() 让 epoch 加一，之前所有句子的迟到结果都会在每一步被丢弃，播放队列里的也会被移除。
/// </summary>
public sealed class TranslationChannel
{
    private readonly ChannelOptions _opt;
    private readonly ISpeechServices _services;
    private readonly SpeechQueuePlayer _player;
    private readonly UsageMeter _usage;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<long, (Utterance U, LatencyRecord R)> _inFlight = new();
    private readonly List<string> _recentSource = new();
    private int _epoch;
    private CancellationTokenSource _epochCts = new();
    private Utterance? _current;
    private long _nextId;
    private volatile bool _enabled = true;
    private volatile ChannelStage _stage = ChannelStage.Idle;
    private int _processing;

    public string Name => _opt.Name;
    public int Epoch => Volatile.Read(ref _epoch);
    public ChannelStage Stage => _enabled ? _stage : ChannelStage.Off;
    public bool IsCapturing { get { lock (_lock) return _current != null; } }
    /// <summary>有还没播完的内容（正在识别 / 翻译 / 合成，或者在排队、正在播）。</summary>
    public bool HasPending => Volatile.Read(ref _processing) > 0 || _player.PendingCount > 0;
    /// <summary>给用户一条提示（界面上显示成系统提示）。</summary>
    public void Notice(string text) => Emit(0, SubtitleKind.Info, text);
    public ChannelOptions Options => _opt;
    public SpeechQueuePlayer Player => _player;

    /// <summary>最近一句成功播放的译音（本地重播用）。</summary>
    public (string Text, List<float[]> Audio)? LastPlayed { get; private set; }

    public Func<string, bool>? ShouldDropSource { get; set; }
    /// <summary>网络断着：队友的声音不送去识别（省得每句都报错），自己说话时提示一声。</summary>
    public Func<bool>? IsOffline { get; set; }
    /// <summary>一句话失败时上报，返回归类后的原因。</summary>
    public Func<Exception, FailureKind>? Failed { get; set; }
    /// <summary>一句话的识别、翻译、合成都成功了。</summary>
    public Action? Succeeded { get; set; }
    public event Action<string>? Translated;
    public event Action<SubtitleEvent>? Subtitle;
    public event Action<LatencyRecord>? Completed;
    public event Action<ChannelStage>? StageChanged;
    /// <summary>一句话的合成语音完整播完（参数：句子 id、TtsSampleRate 下的单声道音频）。用于在界面上重听。</summary>
    public event Action<long, float[]>? AudioReady;

    public TranslationChannel(ChannelOptions opt, ISpeechServices services, SpeechQueuePlayer player, UsageMeter usage)
    {
        _opt = opt;
        _services = services;
        _player = player;
        _usage = usage;
        _player.SlotStarted += OnSlotStarted;
        _player.SlotEnded += OnSlotEnded;
        if (opt.HoldBeforeSendMs > 0)
        {
            _player.HoldBeforeStartSeconds = opt.HoldBeforeSendMs / 1000.0;
            _player.SlotHolding += s => Emit(s.Id, SubtitleKind.Holding, s.Text, holdMs: opt.HoldBeforeSendMs);
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (!value) Cancel("通道已关闭", quietIfIdle: true);
            SetStage(value ? ChannelStage.Idle : ChannelStage.Off);
        }
    }

    // ---------- 采集侧 ----------

    public void BeginUtterance(ReadOnlySpan<float> preRoll16k)
    {
        if (!_enabled) return;
        if (IsOffline?.Invoke() == true)
        {
            if (_opt.Direction == Direction.ZhToEn) Notice(T("网络还没恢复，这句没有翻译"));
            return;
        }
        Utterance u;
        lock (_lock)
        {
            if (_current != null) EndUtteranceLocked();
            u = new Utterance(Interlocked.Increment(ref _nextId), Epoch, _epochCts.Token);
            u.Recorded = new List<float>(); // 反馈时附上这句的录音（最近 60 句留在内存里）
            try
            {
                u.Asr = StartAsrSession();
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ex);
                Emit(u.Id, SubtitleKind.Error, T("无法开始识别：") + ex.Message);
                return;
            }
            u.Asr.Partial += t =>
            {
                u.LastPartial = t;
                string shown;
                long id;
                bool paused, previewing;
                lock (_lock)
                {
                    shown = RemoveSpokenPrefix(t, u.ConsumedText);
                    id = u.Id;
                    paused = u.Paused && _current == u;
                    previewing = PreviewAliveLocked(u);
                }
                if (shown.Length > 0 && !previewing) { u.Shown = true; Emit(id, SubtitleKind.Partial, shown); }
                // 停顿中识别结果还在更新（识别比声音慢一点）：用新的结果再推测一次
                if (paused) TrySpeculate(u, SpeculationText(u));
            };
            if (u.Asr is DualLanguageAsr dual)
                dual.EnglishPartialChanged += _ =>
                {
                    bool paused;
                    lock (_lock) paused = u.Paused && _current == u;
                    if (paused) TrySpeculate(u, SpeculationText(u));
                };
            if (_opt.StreamSentences && u.Asr is ISentenceAsr sentences) sentences.SentenceFinal += (sid, text) => OnSentenceFinal(u, sid, text);
            u.Asr.Push(preRoll16k);
            u.Recorded?.AddRange(preRoll16k.ToArray());
            StartPreviewLocked(u);
            u.Preview?.Push(preRoll16k);
            _current = u;
        }
        SetStage(ChannelStage.Listening);
    }

    // ---------- 说话过程中显示的文字 ----------

    /// <summary>
    /// 另开一路识别专门用来显示说话过程中的文字（主识别的中间结果经常整句不对，见 SendConfig.PreviewAsrModel）。
    /// 连续两次结果一致的开头部分正常显示，后面还没确认的尾巴淡色显示。翻译仍用主识别的结果。
    /// </summary>
    private void StartPreviewLocked(Utterance u)
    {
        if (string.IsNullOrWhiteSpace(_opt.PreviewAsrModel)) return;
        try
        {
            u.Preview = _services.StartAsr(new AsrRequest(_opt.AsrLanguageHint, _opt.AsrContext)
            {
                Model = _opt.PreviewAsrModel,
                Hotwords = _opt.PreviewHotwords,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("无法开显示用的识别，改为显示主识别的中间结果：" + ex.Message);
            return;
        }
        u.Preview.Partial += t =>
        {
            string stable, tail;
            long id;
            lock (_lock)
            {
                if (_current != u || u.PreviewDead) return;
                var agreed = AgreedPrefix(t, u.PreviewLast);
                u.PreviewLast = t;
                u.MainAheadTicks = 0;
                (stable, tail) = SplitShown(t, agreed, u.ConsumedText);
                id = u.Id;
            }
            if (stable.Length + tail.Length > 0) { u.Shown = true; Emit(id, SubtitleKind.Partial, stable, tail); }
        };
    }

    /// <summary>
    /// 主识别出了新结果时调用（持有 _lock）：显示用识别还在正常工作就返回 true。
    /// 主识别已经出结果 PreviewStallMs 毫秒了、显示用识别却一直没跟上，就判定它坏了，这句之后都显示主识别的。
    /// </summary>
    private bool PreviewAliveLocked(Utterance u)
    {
        if (u.Preview == null || u.PreviewDead) return false;
        if (u.MainAheadTicks == 0) u.MainAheadTicks = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(u.MainAheadTicks).TotalMilliseconds < _opt.PreviewStallMs) return true;
        u.PreviewDead = true;
        Log.Warn($"{_opt.Name}#{u.Id} 显示用的识别 {_opt.PreviewStallMs} ms 没跟上，改为显示主识别的中间结果");
        return false;
    }

    /// <summary>
    /// 把显示用识别的结果分成“已确认”和“还没确认的尾巴”，并去掉已经单独发出去的分句（边说边翻）。
    /// agreed 是 text 和上一次结果一致的开头部分。
    /// </summary>
    internal static (string Stable, string Tail) SplitShown(string text, string agreed, string spoken)
    {
        var full = RemoveSpokenPrefix(text, spoken);
        var stable = agreed.Length == 0 ? "" : RemoveSpokenPrefix(agreed, spoken);
        if (!full.StartsWith(stable, StringComparison.Ordinal)) return ("", full);
        return (stable, full[stable.Length..]);
    }

    /// <summary>a 里和 b 一致（忽略标点、空格和大小写）的开头部分，保留 a 原样（含紧跟其后的标点）。</summary>
    internal static string AgreedPrefix(string a, string b)
    {
        int j = 0, end = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (!char.IsLetterOrDigit(a[i])) { if (end == i) end = i + 1; continue; }
            while (j < b.Length && !char.IsLetterOrDigit(b[j])) j++;
            if (j >= b.Length || char.ToLowerInvariant(b[j]) != char.ToLowerInvariant(a[i])) break;
            j++;
            end = i + 1;
        }
        return a[..end].TrimEnd();
    }

    /// <summary>这句说完了：显示用识别收尾（拿到用量好计费）后关掉。</summary>
    private void FinishPreview(IAsrSession? preview)
    {
        if (preview == null) return;
        _ = Task.Run(async () =>
        {
            try { await preview.FinishAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            await preview.DisposeAsync().ConfigureAwait(false);
        });
    }

    public void PushAudio(ReadOnlySpan<float> samples16k, float pan = 0)
    {
        lock (_lock)
        {
            var u = _current;
            if (u == null) return;
            u.Asr?.Push(samples16k);
            u.Preview?.Push(samples16k);
            u.Recorded?.AddRange(samples16k.ToArray());
            float energy = 0;
            foreach (var s in samples16k) energy += s * s;
            u.PanSum += pan * energy;
            u.EnergySum += energy;
        }
    }

    public void EndUtterance()
    {
        lock (_lock) EndUtteranceLocked();
    }

    /// <summary>
    /// 语音检测发现正在说的这句停顿了 silentMs 毫秒（还没到判定结束的时长）。记下真正停止说话的时间（统计延迟用）；
    /// 开了推测翻译时，用此刻的识别中间结果先发起翻译。
    /// </summary>
    public void SpeechPaused(int silentMs)
    {
        Utterance? u;
        lock (_lock)
        {
            u = _current;
            if (u == null) return;
            u.Paused = true;
            u.PauseTicks = Stopwatch.GetTimestamp() - (long)(silentMs / 1000.0 * Stopwatch.Frequency);
        }
        TrySpeculate(u, SpeculationText(u));
    }

    /// <summary>
    /// 推测用哪段中间结果：自动判断语种那一路是拉丁字母（多半是英文）就用它；否则（认成了阿拉伯文、中文等）
    /// 用指定英文那一路的，因为最终多半也会改用英文读法。
    /// </summary>
    private static string SpeculationText(Utterance u)
    {
        var p = u.LastPartial;
        if (u.Asr is DualLanguageAsr d && !LooksLatin(p) && d.EnglishPartial.Trim().Length > 0) return d.EnglishPartial;
        return p;
    }

    /// <summary>文字里的字母大多是英文字母。</summary>
    internal static bool LooksLatin(string s)
    {
        int letters = 0, latin = 0;
        foreach (var c in s)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c < 128) latin++;
        }
        return letters > 0 && latin >= letters * 0.8;
    }

    /// <summary>停顿之后又说话了：之前的推测作废（还没返回的取消，省钱）。</summary>
    public void SpeechResumed()
    {
        Speculation? spec;
        lock (_lock)
        {
            var u = _current;
            if (u == null) return;
            u.Paused = false;
            u.PauseTicks = 0;
            spec = u.Spec;
            u.Spec = null;
        }
        spec?.Cancel();
    }

    private void EndUtteranceLocked()
    {
        var u = _current;
        _current = null;
        if (u == null) return;
        FinishPreview(u.Preview);
        u.Preview = null;
        u.EndTicks = Stopwatch.GetTimestamp();
        if (u.PauseTicks == 0) u.PauseTicks = u.EndTicks;
        RememberAudio(u.Id, u.Recorded);
        u.Urgent = IsUrgent(u.Recorded, u.LastPartial);
        // 在句末就占好播放顺序，后面的句子即使先翻译完也要排在它后面
        u.Slot = _player.Enqueue(u.Id, u.Epoch);
        var rec = new LatencyRecord { Channel = _opt.Name, Id = u.Id };
        _inFlight[u.Id] = (u, rec);
        Interlocked.Increment(ref _processing);
        SetStage(ChannelStage.Processing);
        _ = Task.Run(() => ProcessAsync(u, rec));
    }

    /// <summary>
    /// 取消：正在录的这句不再识别，所有未播完的句子（包括正在播的）立刻停止，迟到结果全部丢弃。
    /// </summary>
    /// <summary>
    /// 丢掉正在录的这句，其它句子不受影响：按键只是点了一下（双击取消的那两下），不是在说话。不识别、不翻译、不计入记录。
    /// </summary>
    public void DiscardCurrent()
    {
        Utterance? u;
        lock (_lock)
        {
            u = _current;
            _current = null;
        }
        if (u == null) return;
        foreach (var s in new[] { u.Asr, u.Preview })
        {
            if (s == null) continue;
            s.Abort();
            _ = s.DisposeAsync().AsTask();
        }
        if (u.Shown) Emit(u.Id, SubtitleKind.Dropped, T("按得太短，已忽略"));
        if (Volatile.Read(ref _processing) == 0 && _player.PendingCount == 0 && _enabled) SetStage(ChannelStage.Idle);
        else if (_enabled) SetStage(ChannelStage.Processing);
    }

    /// <param name="quietIfIdle">本来就没有内容可取消时不提示。</param>
    public void Cancel(string reason, bool quietIfIdle = false)
    {
        bool idle = !IsCapturing && !HasPending;
        CancellationTokenSource old;
        Utterance? cur;
        lock (_lock)
        {
            Interlocked.Increment(ref _epoch);
            old = _epochCts;
            _epochCts = new CancellationTokenSource();
            cur = _current;
            _current = null;
        }
        cur?.Asr?.Abort();
        if (cur?.Asr != null) _ = cur.Asr.DisposeAsync().AsTask();
        cur?.Preview?.Abort();
        if (cur?.Preview != null) _ = cur.Preview.DisposeAsync().AsTask();
        _player.CancelBelowEpoch(Epoch, reason);
        // 不 Dispose：在途任务可能还会对它的 Token 注册回调
        try { old.Cancel(); } catch { }
        if (!idle || !quietIfIdle) Emit(0, SubtitleKind.Info, T("已取消（{0}）", T(reason)));
        SetStage(_enabled ? ChannelStage.Idle : ChannelStage.Off);
    }

    /// <summary>识别模型判断出的语种既不是英文也不是中文（多半是噪声被认成了别的语言）。</summary>
    internal static bool IsOtherLanguage(string? language)
        => !string.IsNullOrWhiteSpace(language) && language is not ("en" or "zh" or "yue");

    private const string CjkFillers = "嗯啊呃哦额唉哈呵嘿哎耶哇呀吧喔噢哟呦咳嘻诶欸";

    /// <summary>去掉语气字后的汉字数（“呃，嘿嘿嘿” = 0，“对呀” = 1）。</summary>
    internal static int MeaningfulCjk(string text) => text.Count(c => TextUtil.IsCjk(c) && !CjkFillers.Contains(c));

    /// <summary>
    /// 队友语音的语种：自动判断常把口音重、经过游戏压缩的英文认成中文（Three → 对，Two → 去）或别的语言（Ambush → Em pux），
    /// 然后被当成“对方说中文 / 不是英文”丢掉。所以同时用指定英文再识别一次，按下面的规则选：
    /// 判断是英文 → 用自动结果；判断是中英以外的语言 → 用英文读法；判断是中文但只有一两个字 → 用英文读法；
    /// 更长的中文 → 让翻译模型看两种读法哪种通顺、合场景。How 说明走了哪条规则（日志和回放统计用）。
    /// </summary>
    internal static async Task<(string Text, string? Language, string How)> ResolveReceiveLanguageAsync(
        string autoText, string? autoLanguage, string? englishText, ITranslator judge, CancellationToken ct)
    {
        if (autoLanguage is null or "en") return (autoText, autoLanguage, "auto-en");
        if (string.IsNullOrWhiteSpace(englishText) || IsNoise(englishText)) return (autoText, autoLanguage, "keep:英文读法为空");
        if (IsOtherLanguage(autoLanguage)) return (englishText, "en", "other→en");
        if (MeaningfulCjk(autoText) <= 2 && !autoText.Any(char.IsAsciiLetter)) return (englishText, "en", "short→en");
        try
        {
            return await judge.SpokeEnglishAsync(autoText, englishText, ct).ConfigureAwait(false)
                ? (englishText, "en", "judge→en")
                : (autoText, autoLanguage, "judge→zh");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (autoText, autoLanguage, "keep:判断失败");
        }
    }

    /// <summary>开一句话的识别；需要核对语种时同时开一路指定英文的（见 DualLanguageAsr）。</summary>
    private IAsrSession StartAsrSession()
    {
        var main = _services.StartAsr(AsrRequestFor());
        if (!_opt.AsrEnglishCheck) return main;
        try { return new DualLanguageAsr(main, _services.StartAsr(AsrRequestFor() with { LanguageHint = "en" })); }
        catch (Exception ex)
        {
            Log.Warn("无法开英文识别那一路，只用自动判断：" + ex.Message);
            return main;
        }
    }

    private AsrRequest AsrRequestFor() => new(_opt.AsrLanguageHint, _opt.AsrContext)
    {
        Model = string.IsNullOrWhiteSpace(_opt.AsrModel) ? null : _opt.AsrModel,
        Hotwords = _opt.AsrHotwords,
        VocabularyId = _opt.AsrVocabularyId,
        DisfluencyRemoval = _opt.AsrDisfluencyRemoval,
        MaxSentenceSilenceMs = _opt.StreamSentences ? _opt.StreamSentenceSilenceMs : null,
    };

    /// <summary>
    /// 正在说的这句，识别中间结果是不是停在半截（以 the / of / to / and 之类结尾）。
    /// 断句时用：是的话多等一会儿再结束这句，免得把一句话切成两半分别翻译。
    /// </summary>
    public bool CurrentLooksUnfinished
    {
        get
        {
            Utterance? u;
            lock (_lock) u = _current;
            return u != null && EndsWithFunctionWord(u.LastPartial);
        }
    }

    /// <summary>用缓存的整句音频换一条新连接再识别一次。语种取这次识别自己的结果，不沿用原会话的。</summary>
    private async Task<(string Text, string? Language, string? English)> RetryAsrAsync(float[] audio, CancellationToken ct)
    {
        if (audio.Length == 0) throw new TimeoutException(T("识别超时，且没有可重试的音频"));
        var asr = StartAsrSession();
        try
        {
            asr.Push(audio);
            var text = await asr.FinishAsync(ct).ConfigureAwait(false);
            return (text.Trim(), asr.Language, (asr as DualLanguageAsr)?.EnglishText);
        }
        finally
        {
            _ = asr.DisposeAsync().AsTask();
        }
    }

    // ---------- 处理侧 ----------

    private bool IsStale(Utterance u) => u.Epoch != Epoch || u.Token.IsCancellationRequested;

    private double MsSinceEnd(Utterance u) => Stopwatch.GetElapsedTime(u.EndTicks).TotalMilliseconds;

    private Task ProcessAsync(Utterance u, LatencyRecord rec) => RunGuardedAsync(u, rec, voice: SpeakerVoiceAsync(u), body: async tts =>
    {
        var asr = u.Asr ?? throw new InvalidOperationException(T("没有识别会话"));
        // 边说边翻：按着键时已经单独翻译播出的分句，松键后不再重复
        HashSet<long> consumed;
        string consumedText;
        lock (_lock) { consumed = u.ConsumedSentences.ToHashSet(); consumedText = u.ConsumedText; }
        string source;
        string? language, english;
        try
        {
            // 识别结果迟迟不来或连接出错：用缓存的整句音频换一条新连接再识别一次（整句一次推完，通常几百毫秒），谁先到用谁
            (source, language, english) = await Hedge.RunAsync<(string, string?, string?)>(
                async ct =>
                {
                    var text = (await asr.FinishAsync(ct).ConfigureAwait(false)).Trim();
                    if (consumed.Count > 0 && asr is ISentenceAsr sa) text = sa.FinalTextExcept(consumed);
                    return (text, asr.Language, (asr as DualLanguageAsr)?.EnglishText);
                },
                async ct =>
                {
                    var r = await RetryAsrAsync(asr.CapturedAudio, ct).ConfigureAwait(false);
                    return consumed.Count > 0 ? (RemoveSpokenPrefix(r.Text, consumedText), r.Language, r.English) : r;
                },
                TimeSpan.FromMilliseconds(_opt.AsrBackupAfterMs), u.Token,
                why => Log.Warn($"{_opt.Name}#{u.Id} 识别{why}，用新连接再识别一次")).ConfigureAwait(false);
        }
        finally
        {
            rec.AudioSeconds = asr.AudioSeconds;
            _ = asr.DisposeAsync().AsTask();
        }
        rec.EndToAsrMs = MsSinceEnd(u);
        if (_opt.AsrEnglishCheck && !IsStale(u))
        {
            var r = await ResolveReceiveLanguageAsync(source, language, english, _services.Translator, u.Token).ConfigureAwait(false);
            if (r.How != "auto-en") Log.Info($"{_opt.Name}#{u.Id} 语种 {language}：{source} / 英文读法：{english} → {r.How}");
            (source, language) = (r.Text, r.Language);
        }
        if (u.Recorded != null && _opt.SaveAudioDir != null) SaveRecording(u, consumedText + source);
        if (u.Recorded != null && !IsNoise(source)) _opt.Urgency?.Learn(UrgencyMeter.Measure(u.Recorded, consumedText + source));
        await TranslateAndSpeakAsync(u, rec, source, language, tts).ConfigureAwait(false);
    });

    /// <summary>边说边翻：按着键时识别出的一个完整分句，单独翻译、播出（不经过识别收尾）。</summary>
    private Task ProcessSegmentAsync(Utterance seg, LatencyRecord rec, string text) => RunGuardedAsync(seg, rec, tts =>
    {
        rec.EndToAsrMs = 0;
        return TranslateAndSpeakAsync(seg, rec, text, null, tts);
    });

    /// <summary>一句话的处理：合成连接先预热；出错、取消、超时统一收尾。</summary>
    private async Task RunGuardedAsync(Utterance u, LatencyRecord rec, Func<ITtsSession, Task> body, Task<TtsVoice>? voice = null)
    {
        var slot = u.Slot!;
        ITtsSession? tts = null;
        try
        {
            // 合成连接与识别收尾、翻译并行预热
            u.Voice = voice != null ? await voice.ConfigureAwait(false) : _opt.Tts;
            if (u.Urgent)
            {
                u.Voice = UrgencyMeter.Urgent(u.Voice);
                Log.Info($"{_opt.Name}#{u.Id} 听出你喊得急，英文读快一点、响一点");
            }
            tts = _services.PrepareTts(u.Voice);
            await body(tts).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Drop(slot, rec, "cancelled");
        }
        catch (Exception ex)
        {
            if (IsStale(u)) { Drop(slot, rec, "cancelled"); }
            else
            {
                var kind = Failed?.Invoke(ex) ?? ServiceFailure.Classify(ex);
                if (kind == FailureKind.Network) Emit(u.Id, SubtitleKind.Dropped, T("连不上服务器，这句没有翻译"));
                else Emit(u.Id, SubtitleKind.Error, kind switch
                {
                    FailureKind.Timeout => T("处理超时，本句已放弃"),
                    FailureKind.Other or FailureKind.None => T("本句失败：") + ex.Message,
                    _ => T("本句失败：") + ServiceFailure.Title(kind),
                });
                Log.Warn($"{_opt.Name}#{u.Id} 失败：{ex}");
                Drop(slot, rec, "error");
            }
        }
        finally
        {
            // 这句被过滤或出错时，停顿时先发的翻译不再需要
            Speculation? spec, ready;
            lock (_lock) { spec = u.Spec; u.Spec = null; ready = u.Ready; u.Ready = null; }
            spec?.Cancel();
            ready?.Cancel();
            if (tts != null) _ = tts.DisposeAsync().AsTask();
            if (Interlocked.Decrement(ref _processing) == 0 && Stage == ChannelStage.Processing)
                SetStage(_player.IsActive ? ChannelStage.Speaking : ChannelStage.Idle);
        }
    }

    /// <summary>识别出的原文 → 过滤 → 翻译 → 合成播放。</summary>
    private async Task TranslateAndSpeakAsync(Utterance u, LatencyRecord rec, string source, string? language, ITtsSession tts)
    {
        var slot = u.Slot!;
        rec.Source = source;
        if (IsStale(u)) { Drop(slot, rec, "cancelled"); return; }

        if (IsNoise(source)) { Drop(slot, rec, "empty"); return; }
        Emit(u.Id, SubtitleKind.Source, source);

        if (ShouldDropSource?.Invoke(source) == true)
        {
            Emit(u.Id, SubtitleKind.Dropped, T("疑似回声（与刚发出的译音相同），已忽略"));
            Drop(slot, rec, "echo");
            return;
        }
        if (_opt.SkipIfAlreadyTarget && IsAlreadyTarget(source))
        {
            Emit(u.Id, SubtitleKind.Info, _opt.Direction == Direction.EnToZh ? T("对方说的是中文，不播报") : T("已是英文，不翻译"));
            Drop(slot, rec, "already-target");
            return;
        }
        if (_opt.Direction == Direction.EnToZh && IsOtherLanguage(language))
        {
            Emit(u.Id, SubtitleKind.Info, T("对方说的不是英文（{0}），不播报", language));
            Drop(slot, rec, "other-language");
            return;
        }
        if (_opt.FilterBackchannel && IsBackchannel(source, _opt.KeepSingleWords))
        {
            Emit(u.Id, SubtitleKind.Info, T("语气词，不播报"));
            Drop(slot, rec, "backchannel");
            return;
        }
        if (_opt.FilterBackchannel && IsDanglingFragment(source))
        {
            Emit(u.Id, SubtitleKind.Info, T("半句话，不播报"));
            Drop(slot, rec, "fragment");
            return;
        }

        var context = RecentContext(source, u.Speaker);
        var tr = await TranslateAsync(u, rec, source, context).ConfigureAwait(false);
        if (rec.Quick == "") _opt.Quick?.Observe(source, tr.Text, tr.Confidence);
        rec.EndToMtMs = MsSinceEnd(u);
        rec.Translation = tr.Text;
        if (IsStale(u)) { Drop(slot, rec, "cancelled"); return; }
        if (tr.Confidence == TranslationConfidence.Blocked)
        {
            Emit(u.Id, SubtitleKind.Dropped, _opt.Direction == Direction.EnToZh ? T("内容被平台审核拦截，未播报") : T("内容被平台审核拦截，未发送"));
            Drop(slot, rec, "blocked");
            return;
        }
        if (tr.Confidence == TranslationConfidence.Garbled)
        {
            Emit(u.Id, SubtitleKind.Dropped, _opt.Direction == Direction.EnToZh ? T("没听清，未播报") : T("没听清，未发送，请再说一遍"));
            Drop(slot, rec, "garbled");
            return;
        }
        if (tr.Confidence == TranslationConfidence.Low && IsTooShortToGuess(source))
        {
            // 一两个词还没把握：多半是噪音或听错的碎片，硬翻只会编出一句话
            Emit(u.Id, SubtitleKind.Dropped, _opt.Direction == Direction.EnToZh ? T("没听清，未播报") : T("没听清，未发送，请再说一遍"));
            Drop(slot, rec, "garbled");
            return;
        }
        if (string.IsNullOrWhiteSpace(tr.Text)) { Drop(slot, rec, "empty-translation"); return; }
        var spoken = tr.Confidence == TranslationConfidence.Low && !string.IsNullOrEmpty(_opt.LowConfidencePrefix)
            ? _opt.LowConfidencePrefix + tr.Text : tr.Text;

        slot.Text = spoken;
        if (_opt.FollowPan && u.EnergySum > 1e-6f) slot.Pan = Math.Clamp(u.PanSum / u.EnergySum, -0.8f, 0.8f);
        bool asked = _opt.AddressedToMe?.Invoke(source) == true;
        Emit(u.Id, SubtitleKind.Translation, spoken, holdMs: _opt.HoldBeforeSendMs, askedYou: asked);
        Translated?.Invoke(tr.Text);
        // 提示音接在这句前面放（排队时也对得上是哪一句）；后面空一小段再开口
        if (asked)
            slot.SetIntro([.. CueProvider.Make(Cue.AskedYou, _services.TtsSampleRate), .. new float[_services.TtsSampleRate / 12]]);

        if (_opt.LeadInMs > 0) _player.Append(slot, LeadIn(_services.TtsSampleRate));

        // 前一句卡住太久时播放器会先跳过它、播后面的；已经跳过就不必再合成
        if (slot.Cancelled) { Drop(slot, rec, slot.EndReason ?? "cancelled"); return; }

        // 前面排着的中文还没播完：这句读快一点（反正要排队，这时换一条合成连接不耽误什么）
        var warmed = u.Voice ?? _opt.Tts;
        var voice = u.Voice = Paced(warmed);

        // 快查的短句：这一局合成过同样的话（同一个音色）就直接播上次的声音
        var clipKey = rec.Quick != "" && _opt.ClipCache != null && SpeechClipCache.Cacheable(spoken)
            ? SpeechClipCache.Key(voice, spoken) : null;
        Speculation? ready;
        lock (_lock) { ready = u.Ready; u.Ready = null; }
        bool played = false;
        if (ready?.Audio != null && ready.Spoken == spoken && ready.Voice != null && FastEnough(ready.Voice, voice))
        {
            // 停顿时已经按同样的译文、同样的音色合成了（可能还在合成）：边取边播
            bool first = true;
            played = await ready.Audio.StreamAsync(pcm =>
            {
                if (first) { first = false; rec.EndToTtsFirstMs = MsSinceEnd(u); }
                _player.Append(slot, pcm);
            }, u.Token).ConfigureAwait(false);
            if (played && clipKey != null && ready.Audio.Complete is { } all) _opt.ClipCache!.Put(clipKey, all);
            if (!played) Log.Warn($"{_opt.Name}#{u.Id} 提前合成的声音不能用，重新合成");
        }
        else ready?.Cancel();

        if (played) { }
        else if (clipKey != null && _opt.ClipCache!.TryGet(clipKey, out var clip))
        {
            rec.EndToTtsFirstMs = MsSinceEnd(u);
            foreach (var pcm in clip) _player.Append(slot, pcm);
        }
        else
        {
            int before = slot.History.Count;
            // 预热好的连接语速是定好的，要读快就另开一条
            var faster = voice == warmed ? null : _services.PrepareTts(voice);
            try { await SpeakAsync(faster ?? tts, spoken, u, slot, rec).ConfigureAwait(false); }
            finally { if (faster != null) _ = faster.DisposeAsync().AsTask(); }
            Succeeded?.Invoke();
            if (clipKey != null && !IsStale(u) && !slot.Cancelled) _opt.ClipCache!.Put(clipKey, slot.History.Skip(before).ToList());
        }

        if (IsStale(u)) { Drop(slot, rec, "cancelled"); return; }
        _player.Complete(slot);
    }

    // ---------- 语气跟着你走 ----------

    /// <summary>这段话和你平时比喊得急不急（开关关着时一律不急）。</summary>
    private bool IsUrgent(IReadOnlyList<float>? audio, string text)
        => _opt.MatchTone && _opt.Urgency is { } meter && audio is { Count: > 0 } && meter.IsUrgent(UrgencyMeter.Measure(audio, text));

    // ---------- 积压时读快一点 ----------

    /// <summary>前面排着超过这么多秒还没播完，后面的句子读快约四分之一；追上后恢复。</summary>
    internal const double CatchUpBacklogSeconds = 1.5;
    private const double CatchUpFactor = 1.25;

    /// <summary>按当前积压决定这句用多快的声音。Qwen3 的音色不支持调语速。</summary>
    private TtsVoice Paced(TtsVoice voice)
        => _opt.CatchUp && _player.BacklogSeconds > CatchUpBacklogSeconds && !Qwen3TtsSession.Handles(voice.Model)
            ? voice with { Rate = Math.Min(2.0, voice.Rate * CatchUpFactor) }
            : voice;

    /// <summary>提前合成好的能不能用：音色、风格一样，语速不比现在需要的慢（已经追上时，快一点的照样能播）。</summary>
    private static bool FastEnough(TtsVoice have, TtsVoice want) => have with { Rate = want.Rate } == want && have.Rate >= want.Rate - 0.001;

    // ---------- 边说边翻 ----------

    private const string SentenceEnds = "。？！?!.…";

    /// <summary>
    /// 按着说话键时识别服务给出了一个分句的终稿：凑成一个完整的句子（以句号、问号、感叹号结尾，至少两个字）就单独翻译播出，
    /// 剩下的继续听。这张卡片（id）留给这个分句，按键这句换一个新 id 继续显示后面的内容。
    /// </summary>
    private void OnSentenceFinal(Utterance u, long sentenceId, string text)
    {
        lock (_lock)
        {
            // 已经松开按键（或被取消）：剩下的部分松键时一起处理
            if (_current != u || u.Epoch != Epoch) return;
            u.PendingSentences.Add((sentenceId, text));
            var joined = string.Concat(u.PendingSentences.Select(p => p.Text)).Trim();
            if (!IsCompleteSegment(joined)) return;

            var segId = u.Id;
            u.Id = Interlocked.Increment(ref _nextId);
            foreach (var p in u.PendingSentences) u.ConsumedSentences.Add(p.Id);
            u.ConsumedText += string.Concat(u.PendingSentences.Select(p => p.Text));
            u.PendingSentences.Clear();

            var seg = new Utterance(segId, u.Epoch, u.Token)
            {
                EndTicks = Stopwatch.GetTimestamp(),
                PanSum = u.PanSum,
                EnergySum = u.EnergySum,
            };
            seg.Slot = _player.Enqueue(segId, seg.Epoch);
            seg.Urgent = IsUrgent(u.Recorded, u.ConsumedText);
            var rec = new LatencyRecord { Channel = _opt.Name, Id = segId };
            _inFlight[segId] = (seg, rec);
            Interlocked.Increment(ref _processing);
            SetStage(ChannelStage.Processing);
            Log.Info($"{_opt.Name}#{segId} 边说边翻：先发出“{joined}”");
            _ = Task.Run(() => ProcessSegmentAsync(seg, rec, joined));
        }
    }

    /// <summary>能单独发出去的分句：以句末标点结尾，去掉语气字后至少两个字（英文至少两个词），且不是停在半截的虚词结尾。</summary>
    internal static bool IsCompleteSegment(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || !SentenceEnds.Contains(text[^1])) return false;
        if (TextUtil.CjkRatio(text) > 0.5) return MeaningfulCjk(text) >= 2;
        return System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z']+").Count >= 2 && !EndsWithFunctionWord(text.TrimEnd(SentenceEnds.ToCharArray()));
    }

    /// <summary>识别中间结果里去掉已经单独发出去的部分（卡片上只显示还没发的）。</summary>
    internal static string RemoveSpokenPrefix(string text, string spoken)
    {
        if (string.IsNullOrEmpty(spoken)) return text;
        if (text.StartsWith(spoken, StringComparison.Ordinal)) return text[spoken.Length..].TrimStart();
        // 重新识别的文字和原来的不完全一样：按“去掉标点空格后的字数”对齐
        int need = spoken.Count(char.IsLetterOrDigit), i = 0;
        while (i < text.Length && need > 0) { if (char.IsLetterOrDigit(text[i])) need--; i++; }
        while (i < text.Length && !char.IsLetterOrDigit(text[i])) i++;
        return text[i..];
    }

    /// <summary>
    /// 合成并把声音交给播放队列。第一段声音迟迟不来（合成服务偶尔会卡住好几秒，后面的句子也被堵住）或直接失败时，
    /// 用新连接并行再合成一次：哪边先出声就用哪边，另一边取消，两边的声音不会混在一起。返回计费字符数。
    /// </summary>
    private async Task<int> SpeakAsync(ITtsSession primary, string text, Utterance u, SpeechSlot slot, LatencyRecord rec)
    {
        var gate = new object();
        int winner = 0;
        var firstAudio = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = new CancellationTokenSource?[3];

        Task<int> Attempt(int n, ITtsSession s)
        {
            var c = CancellationTokenSource.CreateLinkedTokenSource(u.Token);
            lock (gate)
            {
                cts[n] = c;
                if (winner != 0 && winner != n) c.Cancel();
            }
            try
            {
                return s.SpeakAsync(text, pcm =>
                {
                    if (IsStale(u)) return;
                    lock (gate)
                    {
                        if (winner == 0)
                        {
                            winner = n;
                            rec.EndToTtsFirstMs = MsSinceEnd(u);
                            cts[3 - n]?.Cancel();
                            firstAudio.TrySetResult();
                        }
                        if (winner != n) return;
                    }
                    _player.Append(slot, pcm);
                }, c.Token);
            }
            catch (Exception ex) { return Task.FromException<int>(ex); }
        }

        var t1 = Attempt(1, primary);
        var wait = _opt.TtsBackupAfterMs > 0 ? TimeSpan.FromMilliseconds(_opt.TtsBackupAfterMs) : Timeout.InfiniteTimeSpan;
        try { await Task.WhenAny(firstAudio.Task, t1).WaitAsync(wait, u.Token).ConfigureAwait(false); }
        catch (TimeoutException) { }
        u.Token.ThrowIfCancellationRequested();
        if (firstAudio.Task.IsCompleted || t1.IsCompletedSuccessfully) return await t1.ConfigureAwait(false);

        Log.Warn($"{_opt.Name}#{u.Id} 合成{(t1.IsFaulted ? "失败：" + t1.Exception!.InnerException?.Message : $" {wait.TotalMilliseconds:F0} ms 没出声")}，用新连接再合成一次");
        var backup = _services.PrepareTts(u.Voice ?? _opt.Tts);
        try
        {
            var t2 = Attempt(2, backup);
            var both = Task.WhenAll(t1, t2);
            await Task.WhenAny(firstAudio.Task, both).WaitAsync(u.Token).ConfigureAwait(false);
            Observe(t1); Observe(t2);
            if (firstAudio.Task.IsCompleted) return await (winner == 1 ? t1 : t2).ConfigureAwait(false);
            // 两边都没出声就结束了：有一边正常结束就算成功（空内容），否则报第二次的错
            if (t2.IsCompletedSuccessfully) return t2.Result;
            if (t1.IsCompletedSuccessfully) return t1.Result;
            return await t2.ConfigureAwait(false);
        }
        finally
        {
            _ = backup.DisposeAsync().AsTask();
        }

        static void Observe(Task t) => t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private void Drop(SpeechSlot slot, LatencyRecord rec, string reason)
    {
        _player.Cancel(slot, reason);
        if (string.IsNullOrEmpty(rec.Outcome)) rec.Outcome = reason;
    }

    private void OnSlotStarted(SpeechSlot slot)
    {
        if (_inFlight.TryGetValue(slot.Id, out var e))
        {
            e.R.EndToPlayMs = Stopwatch.GetElapsedTime(e.U.EndTicks).TotalMilliseconds;
            e.R.SpeechEndToPlayMs = Stopwatch.GetElapsedTime(e.U.PauseTicks != 0 ? e.U.PauseTicks : e.U.EndTicks).TotalMilliseconds;
        }
        if (_opt.HoldBeforeSendMs > 0) Emit(slot.Id, SubtitleKind.Playing, slot.Text);
        SetStage(ChannelStage.Speaking);
    }

    private void OnSlotEnded(SpeechSlot slot)
    {
        if (_inFlight.TryRemove(slot.Id, out var e))
        {
            if (string.IsNullOrEmpty(e.R.Outcome)) e.R.Outcome = slot.EndReason ?? "done";
            if (slot.EndReason == "stale") Emit(slot.Id, SubtitleKind.Dropped, T("排队太久，已跳过过时内容：") + slot.Text);
            if (slot.EndReason == "skipped") Emit(slot.Id, SubtitleKind.Dropped, T("这句卡住太久，先播后面的") + (string.IsNullOrEmpty(slot.Text) ? "" : "：" + slot.Text));
            if (slot.EndReason == "done" && slot.History.Count > 0)
            {
                LastPlayed = (slot.Text, slot.History);
                AudioReady?.Invoke(slot.Id, slot.History.SelectMany(c => c).ToArray());
            }
            Completed?.Invoke(e.R);
        }
        if (_player.PendingCount == 0 && Volatile.Read(ref _processing) == 0 && _enabled)
            SetStage(IsCapturing ? ChannelStage.Listening : ChannelStage.Idle);
    }

    private const int RecentAudioMax = 60;
    private readonly ConcurrentDictionary<long, float[]> _recentAudio = new();
    private readonly ConcurrentQueue<long> _recentAudioOrder = new();

    /// <summary>最近 60 句的识别音频（16 kHz 单声道），反馈时附上；找不到返回 null。</summary>
    public float[]? RecentAudio(long id) => _recentAudio.TryGetValue(id, out var a) ? a : null;

    /// <summary>最近几句的识别音频（停止翻译时留一份，停止后还能反馈）。</summary>
    public IReadOnlyDictionary<long, float[]> RecentAudioSnapshot() => new Dictionary<long, float[]>(_recentAudio);

    private void RememberAudio(long id, List<float>? recorded)
    {
        if (recorded == null || recorded.Count == 0) return;
        _recentAudio[id] = recorded.ToArray();
        _recentAudioOrder.Enqueue(id);
        while (_recentAudioOrder.Count > RecentAudioMax && _recentAudioOrder.TryDequeue(out var old)) _recentAudio.TryRemove(old, out _);
    }

    private void SaveRecording(Utterance u, string recognized)
    {
        var samples = u.Recorded!.ToArray();
        var dir = _opt.SaveAudioDir!;
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(dir);
                var name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{(_opt.Direction == Direction.EnToZh ? "recv" : "send")}-{u.Id}";
                using (var w = new NAudio.Wave.WaveFileWriter(Path.Combine(dir, name + ".wav"), new NAudio.Wave.WaveFormat(16000, 16, 1)))
                    w.Write(PcmConvert.FloatToPcm16(samples));
                File.WriteAllText(Path.Combine(dir, name + ".txt"), recognized);
            }
            catch (Exception ex) { Log.Warn("保存识别音频失败：" + ex.Message); }
        });
    }

    private readonly Dictionary<string, List<string>> _recentBySpeaker = new();

    /// <summary>
    /// 翻译参考的前几句，并把这句记进去。区分队友时按队友分开（不把两个人的话串在一起理解）；判断不了是谁时用所有人的。
    /// </summary>
    private List<string> RecentContext(string source, string? speaker = null)
    {
        lock (_recentSource)
        {
            var ctx = PeekContext(speaker);
            if (speaker != null)
            {
                var mine = _recentBySpeaker[speaker];
                mine.Add(source);
                if (mine.Count > 6) mine.RemoveAt(0);
            }
            _recentSource.Add(source);
            if (_recentSource.Count > 6) _recentSource.RemoveAt(0);
            return ctx;
        }
    }

    /// <summary>只读前几句、不把这句记进去（推测翻译用：推测的文字不一定是最终说的话）。</summary>
    private List<string> PeekContext(string? speaker)
    {
        lock (_recentSource)
        {
            if (speaker == null) return _recentSource.ToList();
            if (!_recentBySpeaker.TryGetValue(speaker, out var mine)) _recentBySpeaker[speaker] = mine = new();
            return mine.ToList();
        }
    }

    // ---------- 推测翻译 ----------

    /// <summary>停顿时先发出的一次翻译。</summary>
    private sealed class Speculation(string source, CancellationTokenSource cts)
    {
        public string Source { get; } = source;
        public CancellationToken Token => cts.Token;
        public Task<TranslationResult> Task { get; set; } = null!;
        /// <summary>译文出来后马上开始合成的声音（只对有把握的译文）；没合成为 null。</summary>
        public SpeechBuffer? Audio { get; set; }
        /// <summary>合成的是哪段文字、用的哪个音色：和正式播报的不一样就不能用。</summary>
        public string? Spoken { get; set; }
        public TtsVoice? Voice { get; set; }
        public void Cancel() { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
    }

    /// <summary>
    /// 推测的译文出来后马上合成（停顿还没结束、识别还没收尾时就开始），最终文字对上时直接播，省掉合成首包的时间。
    /// 区分队友且按队友换音色时，这时还不知道是谁，用默认音色猜；猜错了就不用。
    /// </summary>
    private void StartSpeculativeSpeech(Utterance u, Speculation spec, string spoken)
    {
        if (spec.Token.IsCancellationRequested || IsStale(u)) return;
        var voice = Paced(_opt.VoiceForSpeaker?.Invoke(null) ?? _opt.Tts);
        if (_opt.ClipCache != null && SpeechClipCache.Cacheable(spoken) && _opt.ClipCache.TryGet(SpeechClipCache.Key(voice, spoken), out _)) return;
        var buffer = new SpeechBuffer();
        (spec.Spoken, spec.Voice, spec.Audio) = (spoken, voice, buffer);
        _ = Task.Run(async () =>
        {
            ITtsSession? tts = null;
            try
            {
                tts = _services.PrepareTts(voice);
                await tts.SpeakAsync(spoken, buffer.Add, spec.Token).ConfigureAwait(false);
                buffer.Finish(ok: true);
            }
            catch (Exception ex)
            {
                buffer.Finish(ok: false);
                if (ex is not OperationCanceledException) Log.Warn($"{_opt.Name}#{u.Id} 提前合成失败：{ex.Message}");
            }
            finally
            {
                if (tts != null) _ = tts.DisposeAsync().AsTask();
            }
        });
    }

    /// <summary>边合成边取的一段声音：播放方可以在合成还没结束时就开始取。</summary>
    internal sealed class SpeechBuffer
    {
        private readonly object _lock = new();
        private readonly List<float[]> _chunks = new();
        private bool _done, _failed;
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(float[] chunk)
        {
            lock (_lock) { _chunks.Add(chunk); Signal(); }
        }

        public void Finish(bool ok)
        {
            lock (_lock) { _done = true; _failed = !ok; Signal(); }
        }

        private void Signal()
        {
            var s = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            s.TrySetResult();
        }

        /// <summary>合成完整结束时的全部声音（还没结束或失败返回 null）。</summary>
        public List<float[]>? Complete { get { lock (_lock) return _done && !_failed ? _chunks.ToList() : null; } }

        /// <summary>把已有的和之后合成出来的声音依次交给 sink。一段声音都没有就失败时返回 false（由调用方重新合成）。</summary>
        public async Task<bool> StreamAsync(Action<float[]> sink, CancellationToken ct)
        {
            int i = 0;
            while (true)
            {
                Task wait;
                lock (_lock)
                {
                    while (i < _chunks.Count) sink(_chunks[i++]);
                    if (_done) return !_failed || i > 0;
                    wait = _changed.Task;
                }
                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 比较推测用的文字和最终识别结果：只比字母、数字、汉字和问号（大小写、标点、停顿省略号不算），
    /// 问号要比：“You're down?” 和 “You're down.” 意思不一样。
    /// </summary>
    internal static bool SameText(string a, string b)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '?' or '？').Select(c => c == '？' ? '?' : c).ToArray());
        var na = Norm(a);
        return na.Length > 0 && na == Norm(b);
    }

    /// <summary>
    /// 停顿时用这段中间结果先翻译。过滤规则和正式处理一样：语气词、回声、已经是中文、半截话、快查能查到的，都不推测（不花冤枉钱）。
    /// 和上一次推测的文字相同就不重复发；每句最多 MaxSpeculations 次。
    /// </summary>
    private void TrySpeculate(Utterance u, string partial)
    {
        if (!_opt.Speculate) return;
        var text = partial.Trim();
        if (!WorthTranslating(text) || EndsWithFunctionWord(text)) return;
        // 快查能查到的：不用翻译，只提前合成
        string? quick = _opt.Quick != null && _opt.Quick.TryLookup(text, out var q, out _) ? q : null;

        Speculation? old;
        Speculation spec;
        lock (_lock)
        {
            if (_current != u || !u.Paused || IsStale(u) || u.ConsumedText.Length > 0) return;
            if (u.Spec != null && SameText(u.Spec.Source, text)) return;
            if (u.SpecCount >= _opt.MaxSpeculations) return;
            old = u.Spec;
            spec = new Speculation(text, CancellationTokenSource.CreateLinkedTokenSource(u.Token));
            var ctx = PeekContext(u.Speaker);
            if (quick == null) u.SpecCount++;
            spec.Task = quick != null
                ? Task.FromResult(new TranslationResult(quick, 0, 0))
                : Task.Run(async () =>
                {
                    var r = await _services.Translator.TranslateAsync(text, _opt.Direction, ctx, spec.Token).ConfigureAwait(false);
                    // 有把握的译文马上开始合成；放在这个任务里，等它返回的一方拿到结果时合成已经开始了
                    if (r.Confidence == TranslationConfidence.High && !string.IsNullOrWhiteSpace(r.Text)) StartSpeculativeSpeech(u, spec, r.Text);
                    return r;
                }, spec.Token);
            _ = spec.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            u.Spec = spec;
        }
        old?.Cancel();
        if (quick != null) StartSpeculativeSpeech(u, spec, quick);
        Log.Info($"{_opt.Name}#{u.Id} 停顿，先{(quick != null ? "合成" : "翻译")}：{text}");
    }

    /// <summary>值得翻译（推测和正式处理共用的过滤）：不是噪声、回声、已经是目标语言、语气词或半句话。</summary>
    private bool WorthTranslating(string source)
    {
        if (IsNoise(source)) return false;
        if (ShouldDropSource?.Invoke(source) == true) return false;
        if (_opt.SkipIfAlreadyTarget && IsAlreadyTarget(source)) return false;
        if (_opt.FilterBackchannel && (IsBackchannel(source, _opt.KeepSingleWords) || IsDanglingFragment(source))) return false;
        return true;
    }

    /// <summary>
    /// 翻译这句：快查命中直接用；推测过且最终文字相同就等推测的结果（迟迟不来时照常再发一次，谁先到用谁）；
    /// 否则作废推测，照常翻译。
    /// </summary>
    private async Task<TranslationResult> TranslateAsync(Utterance u, LatencyRecord rec, string source, List<string> context)
    {
        Speculation? spec;
        lock (_lock) { spec = u.Spec; u.Spec = null; rec.Speculations = u.SpecCount; }

        if (_opt.Quick != null && _opt.Quick.TryLookup(source, out var quick, out var how))
        {
            // 停顿时已经按同一句提前合成了：留着用
            if (spec != null && SameText(spec.Source, source)) u.Ready = spec; else spec?.Cancel();
            rec.Quick = how;
            Log.Info($"{_opt.Name}#{u.Id} 快查（{how}）：{source} → {quick}");
            return new TranslationResult(quick, 0, 0);
        }

        Func<CancellationToken, Task<TranslationResult>> fresh = ct => _services.Translator.TranslateAsync(source, _opt.Direction, context, ct);
        if (spec != null && SameText(spec.Source, source) && !spec.Task.IsFaulted && !spec.Task.IsCanceled)
        {
            rec.Speculation = "hit";
            u.Ready = spec;
            return await Hedge.RunAsync(ct => spec.Task.WaitAsync(ct), fresh,
                TimeSpan.FromMilliseconds(_opt.MtBackupAfterMs), u.Token,
                why => Log.Warn($"{_opt.Name}#{u.Id} 推测的翻译{why}，再发一次")).ConfigureAwait(false);
        }
        if (spec != null)
        {
            rec.Speculation = "miss";
            spec.Cancel();
            Log.Info($"{_opt.Name}#{u.Id} 推测没用上：先翻的“{spec.Source}”，最终是“{source}”");
        }
        return await Hedge.RunAsync(fresh, fresh,
            TimeSpan.FromMilliseconds(_opt.MtBackupAfterMs), u.Token,
            why => Log.Warn($"{_opt.Name}#{u.Id} 翻译{why}，再发一次")).ConfigureAwait(false);
    }

    /// <summary>
    /// 区分队友：和识别收尾同时算这句的声纹（几十毫秒），确定是哪个队友后再选这句的合成音色。
    /// 没开区分队友时返回 null（用默认音色）；最多等 400 毫秒，算不出来就当判断不了。
    /// </summary>
    private Task<TtsVoice>? SpeakerVoiceAsync(Utterance u)
    {
        var tracker = _opt.Speakers;
        if (tracker == null) return null;
        var audio = RecentAudio(u.Id);
        return Task.Run(async () =>
        {
            string? speaker = null;
            if (audio != null)
            {
                var id = u.Id;
                try { speaker = await Task.Run(() => tracker.Identify(id, audio)).WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false); }
                catch (TimeoutException) { Log.Warn($"{_opt.Name}#{u.Id} 区分队友超时，这句不标队友"); }
            }
            u.Speaker = speaker;
            if (speaker != null) Emit(u.Id, SubtitleKind.Speaker, speaker);
            return _opt.VoiceForSpeaker?.Invoke(speaker) ?? _opt.Tts;
        });
    }

    /// <summary>某句话是哪个队友（区分队友时）。</summary>
    public string? SpeakerOf(long id) => _opt.Speakers?.Clusterer.SpeakerOf(id);

    private bool IsAlreadyTarget(string text)
    {
        var r = TextUtil.CjkRatio(text);
        return _opt.Direction == Direction.EnToZh ? r > 0.6 : r < 0.1 && text.Any(char.IsLetter);
    }

    private static readonly HashSet<string> Fillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "hmm", "hm", "mm", "mmm", "uh", "um", "uhm", "er", "erm", "ah", "eh", "oh", "huh", "ha",
        "嗯", "啊", "呃", "哦", "额", "唉", "哈", "嗯嗯", "啊啊",
    };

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

    /// <summary>
    /// 附和类语气词（yeah / okay / thank you sir / oh my god…）或不成句的单个词：只显示字幕，不播报。
    /// keepSingleWords：单独说也要播的游戏词（术语表里的 contract、chopper 之类），小写。
    /// </summary>
    internal static bool IsBackchannel(string text, IReadOnlySet<string>? keepSingleWords = null)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), @"[a-z']+").Select(m => m.Value).ToList();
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

    internal static bool EndsWithFunctionWord(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), @"[a-z']+");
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
    internal static bool IsDanglingFragment(string text)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z']+").Count;
        var t = text.TrimEnd();
        if (t.EndsWith('?') || t.EndsWith('？') || t.EndsWith('!') || t.EndsWith('！')) return false;
        return words is > 0 and <= 3 && EndsWithFunctionWord(text);
    }

    internal static bool IsTooShortToGuess(string text)
        => TextUtil.CjkRatio(text) > 0.5
            ? text.Count(TextUtil.IsCjk) <= 3
            : System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z']+").Count <= 2;

    /// <summary>空内容、纯标点或纯语气词（hmm、uh、嗯、呃……）不翻译也不播报。</summary>
    internal static bool IsNoise(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.All(c => !char.IsLetterOrDigit(c))) return true;
        var parts = text.Split(new[] { ' ', ',', '.', '!', '?', '，', '。', '！', '？', '…', '、' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(Fillers.Contains);
    }

    private float[] LeadIn(int rate)
    {
        var n = rate * _opt.LeadInMs / 1000;
        var rnd = new Random(1);
        var buf = new float[n];
        for (int i = 0; i < n; i++) buf[i] = (float)(rnd.NextDouble() * 2 - 1) * _opt.LeadInLevel;
        return buf;
    }

    private void Emit(long id, SubtitleKind kind, string text, string tail = "", int holdMs = 0, bool askedYou = false)
        => Subtitle?.Invoke(new SubtitleEvent(_opt.Name, id, kind, text, DateTime.Now) { Tail = tail, HoldMs = holdMs, AskedYou = askedYou });

    private void SetStage(ChannelStage s)
    {
        if (_stage == s) return;
        _stage = s;
        StageChanged?.Invoke(Stage);
    }

    private sealed class Utterance(long id, int epoch, CancellationToken token)
    {
        /// <summary>卡片 / 播放顺序用的编号。边说边翻时，已经发出去的分句拿走旧编号，按键这句换新编号。</summary>
        public long Id { get; set; } = id;
        public int Epoch { get; } = epoch;
        public CancellationToken Token { get; } = token;
        public IAsrSession? Asr { get; set; }
        /// <summary>说话过程中显示用的识别（只用来显示，松键时关掉）。</summary>
        public IAsrSession? Preview { get; set; }
        /// <summary>显示用识别上一次的结果（判断哪部分已经确认）。</summary>
        public string PreviewLast { get; set; } = "";
        /// <summary>显示用识别上次出结果之后，主识别第一次出新结果的时刻（0 = 显示用识别没有落后）。</summary>
        public long MainAheadTicks { get; set; }
        /// <summary>显示用识别长时间没动静，这句改回显示主识别的中间结果。</summary>
        public bool PreviewDead { get; set; }
        /// <summary>这句已经在界面上显示过文字。</summary>
        public volatile bool Shown;
        public SpeechSlot? Slot { get; set; }
        public long EndTicks { get; set; }
        public float PanSum { get; set; }
        public float EnergySum { get; set; }
        public List<float>? Recorded { get; set; }
        public volatile string LastPartial = "";
        /// <summary>边说边翻：已经单独发出去的分句（识别分句 id）和它们的文字。</summary>
        public HashSet<long> ConsumedSentences { get; } = new();
        public string ConsumedText { get; set; } = "";
        /// <summary>区分队友：这句是哪个队友（判断不了为 null）。</summary>
        public volatile string? Speaker;
        /// <summary>边说边翻：已经出终稿、但还没凑成完整句子的分句。</summary>
        public List<(long Id, string Text)> PendingSentences { get; } = new();
        /// <summary>正在停顿（语音检测报告了停顿，还没恢复说话）。</summary>
        public bool Paused { get; set; }
        /// <summary>真正停止说话的时刻（最后一次停顿开始；没有停顿记录时等于 EndTicks）。</summary>
        public long PauseTicks { get; set; }
        /// <summary>停顿时先发出的翻译（还没用上）。</summary>
        public Speculation? Spec { get; set; }
        /// <summary>最终文字对上了的那次推测：它提前合成的声音在播报时可以直接用。</summary>
        public Speculation? Ready { get; set; }
        public int SpecCount { get; set; }
        /// <summary>这句实际用的合成音色。</summary>
        public TtsVoice? Voice { get; set; }
        /// <summary>说话时比平时急（语气跟着你走）。</summary>
        public bool Urgent { get; set; }
    }
}
