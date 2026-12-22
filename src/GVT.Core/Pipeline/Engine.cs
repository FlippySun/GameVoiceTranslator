using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Pipeline;

public sealed record EngineStatus(
    bool Running,
    bool SendEnabled, ChannelStage SendStage, bool PttDown, float MicDb, double SendBacklog,
    bool ReceiveEnabled, ChannelStage ReceiveStage, float SourceDb, double ReceiveBacklog,
    bool HoldOriginal, string Usage, string? Warning, bool RawVoice = false);

/// <summary>
/// 把设备、两条翻译通道、混音和快捷键动作组装在一起。
///
/// 发送：真实麦克风 → (按键/VAD) → 中文识别 → 英文 → 英文合成 → 虚拟线 A（游戏里选它当麦克风）
/// 接收：虚拟线 B（游戏语音输出） → VAD → 英文识别 → 中文 → 中文合成 ┐
///                              └→ 原声（可压低 / 临时放大） ──────────┴→ 耳机
/// 发送侧故障时永远保持静音，不会把中文原声放出去。
/// </summary>
public sealed class Engine : IDisposable
{
    private readonly AppConfig _cfg;
    private readonly ISpeechServices _services;
    private readonly Glossary _glossary;
    private readonly string _baseDir;
    private readonly object _pttLock = new();
    private readonly List<IDisposable> _disposables = new();
    private readonly UsageMeter _usage;
    private readonly EchoGuard _echo;
    private readonly LatencyCsv _csv = new();

    private CaptureSource? _mic, _source;
    private OutputMixer? _sendOut, _hpOut;
    private MonoDownmixer? _micDown, _srcDown;
    private PreRollBuffer? _preRoll;
    private VadSegmenter? _sendVad, _recvVad;
    private PassthroughProvider? _passthrough;
    /// <summary>按住说原声：麦克风原声直接混进虚拟麦克风。</summary>
    private PassthroughProvider? _rawVoice;
    private volatile bool _rawDown;
    private Timer? _duckTimer;
    private Timer? _warmTimer;
    private volatile bool _pttDown;
    private readonly PushToTalkTaps _taps = new();
    private volatile bool _holdOriginal;
    private float _lastPan;
    private string? _warning;

    public TranslationChannel? Send { get; private set; }
    /// <summary>区分队友（没开或模型加载失败时为 null）。</summary>
    public GVT.Core.Speakers.SpeakerTracker? Speakers { get; private set; }
    public TranslationChannel? Receive { get; private set; }
    public bool Running { get; private set; }
    public UsageMeter Usage => _usage;
    public string LatencyCsvPath => _csv.FilePath;

    public event Action<SubtitleEvent>? Subtitle;
    public event Action<LatencyRecord>? Latency;
    public event Action? StatusChanged;
    /// <summary>（通道名, 句子 id, 单声道音频）。采样率为 TtsSampleRate。</summary>
    public event Action<string, long, float[]>? UtteranceAudio;
    public int TtsSampleRate => _services.TtsSampleRate;

    public Engine(AppConfig cfg, ISpeechServices services, Glossary glossary, string baseDir)
    {
        _cfg = cfg;
        _services = services;
        _glossary = glossary;
        _baseDir = baseDir;
        _usage = new UsageMeter(cfg.Budget);
        _echo = new EchoGuard(cfg.Receive.EchoSimilarityThreshold, cfg.Receive.EchoWindowSeconds);
        _usage.Changed += OnUsageChanged;
    }

    public void Start()
    {
        if (Running) return;
        try
        {
            StartSend();
            StartReceive();
            _duckTimer = new Timer(_ => UpdateDucking(), null, 0, 20);
            // 预热翻译连接，之后每 90 秒保活一次（安静的对局里连接不会因空闲断开）
            _warmTimer = new Timer(_ => _ = _services.WarmUpAsync(), null, 0, 90_000);
            Running = true;
            Log.Info($"已启动。延迟记录：{_csv.FilePath}");
        }
        catch
        {
            Stop();
            throw;
        }
        StatusChanged?.Invoke();
    }

    private void StartSend()
    {
        var c = _cfg.Send;
        var micDev = DeviceCatalog.FindCapture(c.MicDevice);
        var outDev = DeviceCatalog.FindRender(c.OutputDevice);
        if (DeviceCatalog.LooksVirtualCable(micDev.FriendlyName))
            Warn(T("“我的麦克风”是虚拟设备（{0}），请确认这不是游戏用的那条虚拟线，否则会回环。", micDev.FriendlyName));
        if (!DeviceCatalog.LooksVirtualCable(outDev.FriendlyName))
            Warn(T("译音输出设备“{0}”不像虚拟线。英文译音会直接从这个设备放出来。", outDev.FriendlyName));

        _sendOut = Track(new OutputMixer(outDev));
        var player = new SpeechQueuePlayer(_sendOut.SampleRate, _sendOut.Channels, _services.TtsSampleRate)
        {
            Volume = c.OutputVolume,
            MaxSlotAgeSeconds = _cfg.Budget.MaxSlotAgeSeconds,
        };
        _sendOut.AddInput(player);
        // 原声通路：平时音量为 0，只有按住“说原声”键时才有声音
        _rawVoice = new PassthroughProvider(_sendOut.SampleRate, _sendOut.Channels, initialGain: 0f);
        _sendOut.AddInput(_rawVoice);
        _sendOut.Stopped += ex => DeviceLost("译音输出设备", ex, isSend: true);

        Send = new TranslationChannel(new ChannelOptions
        {
            Name = "发送",
            Direction = Direction.ZhToEn,
            AsrModel = c.AsrModel,
            AsrLanguageHint = c.AsrLanguageHint,
            AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(Direction.ZhToEn) : null,
            PreviewAsrModel = c.PreviewAsrModel,
            HoldBeforeSendMs = Math.Clamp(c.HoldBeforeSendMs, 0, 3000),
            PreviewHotwords = _cfg.DashScope.UseAsrHotwords ? _glossary.HotwordsFor(Direction.ZhToEn) : null,
            Tts = c.ToTts(_cfg.DashScope.TtsModel),
            LeadInMs = c.LeadInMs,
            LeadInLevel = c.LeadInLevel,
            SaveAudioDir = _cfg.Debug.SaveUtteranceAudio ? Path.Combine(Log.LogDirectory, "utterances") : null,
            AsrBackupAfterMs = _cfg.DashScope.AsrBackupAfterMs,
            MtBackupAfterMs = _cfg.DashScope.MtBackupAfterMs,
            TtsBackupAfterMs = _cfg.DashScope.TtsBackupAfterMs,
            // 边说边翻：只在按住说话、并且用 fun-asr（能在按着键时给出分句终稿）时生效
            StreamSentences = c.StreamWhileHolding && c.Gate == GateMode.PushToTalk && SupportsStreamWhileHolding(c.AsrModel),
        }, _services, player, _usage) { Enabled = c.Enabled };
        Wire(Send);
        AttachVocabulary(Send, Direction.ZhToEn, "zh", c.AsrModel);
        Send.Translated += _echo.AddOutgoing;

        _mic = Track(new CaptureSource(micDev));
        _micDown = new MonoDownmixer(_mic.SampleRate, _mic.Channels);
        _preRoll = new PreRollBuffer(16 * c.PreRollMs);
        if (c.Gate == GateMode.VoiceActivity)
        {
            var vad = Track(VoiceDetectorFactory.Create(_cfg.Vad, _baseDir, Log.Warn));
            _sendVad = new VadSegmenter(vad, _cfg.Vad);
            _sendVad.SpeechStart += pre => Send.BeginUtterance(pre);
            _sendVad.SpeechAudio += a => Send.PushAudio(a);
            _sendVad.SpeechEnd += () => Send.EndUtterance();
            Log.Info($"发送侧使用语音激活（{vad.Name}）");
        }
        _mic.Data += OnMicData;
        _mic.Stopped += ex => DeviceLost("我的麦克风", ex, isSend: true);

        _sendOut.Start();
        _mic.Start();
        Log.Info($"发送：{micDev.FriendlyName} → {outDev.FriendlyName}（{_sendOut.SampleRate} Hz/{_sendOut.Channels}ch）");
    }

    private void StartReceive()
    {
        var c = _cfg.Receive;
        var srcDev = DeviceCatalog.FindCapture(c.SourceDevice);
        var hpDev = DeviceCatalog.FindRender(c.HeadphoneDevice);
        if (DeviceCatalog.LooksVirtualCable(hpDev.FriendlyName))
            throw new InvalidOperationException(T("“我的耳机”解析成了虚拟设备 {0}。请在设置里指定真实耳机，否则会产生回环。", hpDev.FriendlyName));
        if (string.Equals(srcDev.FriendlyName, _mic?.DeviceName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("“队友声音来源”和“我的麦克风”是同一个设备，会把自己的话当成队友的话翻译。"));

        _hpOut = Track(new OutputMixer(hpDev));
        _passthrough = new PassthroughProvider(_hpOut.SampleRate, _hpOut.Channels) { TargetGain = OriginalGain(false) };
        var player = new SpeechQueuePlayer(_hpOut.SampleRate, _hpOut.Channels, _services.TtsSampleRate)
        {
            Volume = c.TranslationVolume,
            MaxSlotAgeSeconds = _cfg.Budget.MaxSlotAgeSeconds,
        };
        _hpOut.AddInput(_passthrough);
        _hpOut.AddInput(player);
        _hpOut.Stopped += ex => DeviceLost("我的耳机", ex, isSend: false);

        Speakers = c.SpeakerId ? CreateSpeakerTracker(c) : null;
        Receive = new TranslationChannel(new ChannelOptions
        {
            Name = "接收",
            Direction = Direction.EnToZh,
            AsrModel = c.AsrModel,
            // qwen3-asr 不指定语种：让它自己判断，队友说中文时原样识别成中文
            AsrLanguageHint = Qwen3AsrRealtimeSession.Handles(c.AsrModel) || Qwen3AsrFlashSession.Handles(c.AsrModel) ? null : c.AsrLanguageHint,
            AsrEnglishCheck = c.AsrEnglishCheck && (Qwen3AsrRealtimeSession.Handles(c.AsrModel) || Qwen3AsrFlashSession.Handles(c.AsrModel)),
            AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(Direction.EnToZh) : null,
            Tts = c.ToTts(_cfg.DashScope.TtsModel),
            FollowPan = c.FollowSourcePan,
            SkipIfAlreadyTarget = true,
            FilterBackchannel = c.SkipBackchannel,
            SaveAudioDir = _cfg.Debug.SaveUtteranceAudio ? Path.Combine(Log.LogDirectory, "utterances") : null,
            LowConfidencePrefix = c.LowConfidencePrefix,
            AsrBackupAfterMs = _cfg.DashScope.AsrBackupAfterMs,
            MtBackupAfterMs = _cfg.DashScope.MtBackupAfterMs,
            TtsBackupAfterMs = _cfg.DashScope.TtsBackupAfterMs,
            KeepSingleWords = KeepSingleWordsForReceive(),
            Speakers = Speakers,
            VoiceForSpeaker = VoiceForSpeaker,
            Speculate = c.SpeculativeTranslate,
            MaxSpeculations = c.MaxSpeculationsPerUtterance,
            Quick = Quick = c.QuickCallouts ? new QuickTranslations(_glossary, LoadTranslationCache()) : null,
            ClipCache = c.QuickCallouts ? new SpeechClipCache() : null,
        }, _services, player, _usage) { Enabled = c.Enabled };
        Wire(Receive);
        AttachVocabulary(Receive, Direction.EnToZh, "en", c.AsrModel);
        Receive.ShouldDropSource = _echo.IsEcho;

        var vad = Track(VoiceDetectorFactory.Create(_cfg.Vad, _baseDir, Log.Warn));
        _recvVad = new VadSegmenter(vad, _cfg.Vad)
        {
            // 停顿信号：推测翻译用；没开推测也要，用来统计“真正停止说话 → 开始播报”的延迟
            PauseMs = Math.Clamp(c.SpeculateAfterSilenceMs, 64, Math.Max(64, _cfg.Vad.EndSilenceMs - 64)),
        };
        _recvVad.SpeechStart += pre => Receive.BeginUtterance(pre);
        _recvVad.SpeechAudio += a => Receive.PushAudio(a, _lastPan);
        _recvVad.SpeechPause += ms => Receive.SpeechPaused(ms);
        _recvVad.SpeechResume += () => Receive.SpeechResumed();
        _recvVad.SpeechEnd += () => Receive.EndUtterance();
        _recvVad.LooksUnfinished = () => Receive.CurrentLooksUnfinished;

        _source = Track(new CaptureSource(srcDev));
        _srcDown = new MonoDownmixer(_source.SampleRate, _source.Channels);
        _source.Data += OnSourceData;
        _source.Stopped += ex => DeviceLost("队友声音来源", ex, isSend: false);

        _hpOut.Start();
        _source.Start();
        Log.Info($"接收：{srcDev.FriendlyName} → {hpDev.FriendlyName}（VAD：{vad.Name}）");
    }

    /// <summary>区分队友：加载声纹模型（失败只记日志，不影响翻译）。</summary>
    private GVT.Core.Speakers.SpeakerTracker? CreateSpeakerTracker(ReceiveConfig c)
    {
        var path = Path.IsPathRooted(c.SpeakerModelPath) ? c.SpeakerModelPath : Path.Combine(_baseDir, c.SpeakerModelPath);
        if (!File.Exists(path)) { Log.Warn("找不到声纹模型，不区分队友：" + path); return null; }
        try
        {
            var t = Track(new GVT.Core.Speakers.SpeakerTracker(path, c.SpeakerThreshold));
            Log.Info("区分队友：已加载声纹模型");
            return t;
        }
        catch (Exception ex)
        {
            Log.Warn("声纹模型加载失败，不区分队友：" + ex.Message);
            return null;
        }
    }

    /// <summary>某个队友的合成音色：开了“不同队友用不同音色”时按 A、B、C、D 轮流用设置里的音色，否则都用接收的音色。</summary>
    private TtsVoice VoiceForSpeaker(string? speaker)
    {
        var r = _cfg.Receive;
        var fallback = Receive?.Options.Tts ?? r.ToTts(_cfg.DashScope.TtsModel);
        if (speaker == null || !r.PerSpeakerVoices || r.SpeakerVoices.Count == 0) return fallback;
        var id = r.SpeakerVoices[GVT.Core.Speakers.SpeakerTracker.IndexOf(speaker) % r.SpeakerVoices.Count];
        return string.IsNullOrWhiteSpace(id) ? fallback : VoiceCatalog.Resolve(id, r.TtsRate, r.Style, r.CustomInstruction, _cfg.DashScope.TtsModel, "zh");
    }

    /// <summary>
    /// 翻译进行中改了术语：重新准备识别热词（显示用的识别下一句就用上，翻译用的热词表几秒后建好再用上）。
    /// 翻译本身读的是同一份术语，本来就立即生效。
    /// </summary>
    public void RefreshHotwords()
    {
        if (!Running || !_cfg.DashScope.UseAsrHotwords) return;
        if (Send is { } s)
        {
            s.Options.PreviewHotwords = _glossary.HotwordsFor(Direction.ZhToEn);
            AttachVocabulary(s, Direction.ZhToEn, "zh", _cfg.Send.AsrModel);
        }
        if (Receive is { } r) AttachVocabulary(r, Direction.EnToZh, "en", _cfg.Receive.AsrModel);
    }

    /// <summary>后台准备识别热词表，建好后从下一句开始生效；失败就不用热词。</summary>
    /// <summary>预编译热词表只给 fun-asr 用（qwen3-asr 不支持热词表）。</summary>
    private void AttachVocabulary(TranslationChannel ch, Direction dir, string lang, string? model)
    {
        if (!_cfg.DashScope.UseAsrHotwords) return;
        if (!string.IsNullOrWhiteSpace(model) && !model.StartsWith("fun-asr", StringComparison.OrdinalIgnoreCase)) return;
        var words = _glossary.HotwordsFor(dir);
        if (words.Count == 0) { ch.Options.AsrVocabularyId = null; return; }
        _ = Task.Run(async () =>
        {
            var id = await _services.EnsureVocabularyAsync(words, lang).ConfigureAwait(false);
            if (id != null) ch.Options.AsrVocabularyId = id;
        });
    }

    private void Wire(TranslationChannel ch)
    {
        ch.Subtitle += e => Subtitle?.Invoke(e);
        ch.Completed += r => { _csv.Append(r); Latency?.Invoke(r); };
        ch.StageChanged += _ => StatusChanged?.Invoke();
        ch.AudioReady += (id, audio) => UtteranceAudio?.Invoke(ch.Name, id, audio);
    }

    // ---------- 音频回调（采集线程） ----------

    private void OnMicData(float[] samples)
    {
        // 按住说原声：原声直接进虚拟麦克风，这段不送去识别翻译
        if (_rawDown)
        {
            _rawVoice?.Write(samples, _mic!.Channels, _mic.SampleRate);
            return;
        }
        var m = _micDown!.Process(samples, out _);
        if (m.Length == 0) return;
        if (_sendVad != null) { _sendVad.Push(m); return; }
        lock (_pttLock)
        {
            if (_pttDown) Send?.PushAudio(m);
            else _preRoll!.Push(m);
        }
    }

    private void OnSourceData(float[] samples)
    {
        _passthrough?.Write(samples, _source!.Channels, _source.SampleRate);
        var m = _srcDown!.Process(samples, out var pan);
        _lastPan = pan;
        if (m.Length > 0 && Receive?.Enabled == true) _recvVad!.Push(m);
    }

    // ---------- 快捷键动作 ----------

    public void PushToTalk(bool down)
    {
        if (Send == null || _sendVad != null) return;
        var release = PushToTalkRelease.Speech;
        lock (_pttLock)
        {
            if (down == _pttDown) return;
            _pttDown = down;
            if (down)
            {
                _taps.Down();
                Send.BeginUtterance(_preRoll!.Drain());
            }
            else
            {
                release = _cfg.Send.DoubleTapCancel ? _taps.Up() : PushToTalkRelease.Speech;
                if (release == PushToTalkRelease.Speech) Send.EndUtterance();
                else Send.DiscardCurrent(); // 点的这一下不是在说话
            }
        }
        if (release == PushToTalkRelease.DoubleTap)
        {
            bool pending = Send.HasPending;
            Log.Info(pending ? "双击按住说话键：取消刚说的那句" : "双击按住说话键：没有还没发出的内容");
            if (pending) Send.Cancel("取消本句");
            else Send.Notice(T("刚才那句已经发出去了，取消不了"));
        }
        StatusChanged?.Invoke();
    }

    /// <summary>
    /// 按住说原声：按住期间麦克风原声直接发给队友（不识别、不翻译、不花钱），还没播完的英文译音先暂停、松开后接着播。
    /// 和“按住说话”同时按着时原声优先，这段声音不送去翻译。发送用 F8 停止时照样有效（这是用户明确的主动操作）。
    /// </summary>
    public void HoldRawVoice(bool down)
    {
        if (!Running || _rawVoice == null || _rawDown == down) return;
        _rawDown = down;
        _rawVoice.TargetGain = down ? _cfg.Send.RawVoiceVolume : 0f;
        if (Send != null) Send.Player.Paused = down;
        Log.Info(down ? "按住说原声：原声直通队友" : "说原声结束，继续播译音");
        StatusChanged?.Invoke();
    }

    /// <summary>取消本句：丢弃正在录的和尚未发完的英文译音。已经播出去的无法撤回。</summary>
    public void CancelSentence()
    {
        lock (_pttLock) _pttDown = false;
        _sendVad?.ForceEnd();
        Send?.Cancel("取消本句");
    }

    /// <summary>停止发送 / 恢复发送。停止时立即静音虚拟麦克风并丢弃所有待发内容。</summary>
    public void ToggleSend()
    {
        if (Send == null) return;
        lock (_pttLock) _pttDown = false;
        Send.Enabled = !Send.Enabled;
        Log.Info(Send.Enabled ? "发送已恢复" : "发送已停止（虚拟麦克风静音）");
        StatusChanged?.Invoke();
    }

    public void ToggleReceive()
    {
        if (Receive == null) return;
        Receive.Enabled = !Receive.Enabled;
        _recvVad?.ForceEnd();
        Log.Info(Receive.Enabled ? "中文播报已恢复" : "中文播报已停止（原声照常）");
        StatusChanged?.Invoke();
    }

    /// <summary>按住时暂停中文播报、原声放大；松开恢复。</summary>
    public void HoldOriginal(bool down)
    {
        _holdOriginal = down;
        if (Receive != null) Receive.Player.Paused = down;
        StatusChanged?.Invoke();
    }

    /// <summary>在自己耳机里重播上一句中文（不会发给队友）。</summary>
    public void ReplayLast()
    {
        var last = Receive?.LastPlayed;
        if (Receive == null || last == null) return;
        var slot = Receive.Player.Enqueue(-1, Receive.Epoch, last.Value.Text);
        foreach (var chunk in last.Value.Audio.ToList()) Receive.Player.Append(slot, chunk);
        Receive.Player.Complete(slot);
        Subtitle?.Invoke(new SubtitleEvent("接收", -1, SubtitleKind.Info, T("重播：") + last.Value.Text, DateTime.Now));
    }

    /// <summary>音色、风格、语速改动后调用，下一句开始生效。</summary>
    public void ApplyVoiceSettings()
    {
        if (Send != null) Send.Options.Tts = _cfg.Send.ToTts(_cfg.DashScope.TtsModel);
        if (Receive != null) Receive.Options.Tts = _cfg.Receive.ToTts(_cfg.DashScope.TtsModel);
    }

    public void SetListenMode(ReceiveListenMode mode)
    {
        _cfg.Receive.ListenMode = mode;
        StatusChanged?.Invoke();
    }

    private float OriginalGain(bool ttsActive)
    {
        var c = _cfg.Receive;
        if (_holdOriginal || Receive is { Enabled: false }) return 1f;
        return c.ListenMode switch
        {
            ReceiveListenMode.Both => ttsActive ? c.OriginalGainBothDucked : c.OriginalGainBoth,
            _ => ttsActive ? c.OriginalGainTranslationFirstDucked : c.OriginalGainTranslationFirst,
        };
    }

    private void UpdateDucking()
    {
        if (_passthrough == null || Receive == null) return;
        _passthrough.TargetGain = OriginalGain(Receive.Player.IsActive);
    }

    // ---------- 状态与异常 ----------

    public EngineStatus GetStatus() => new(
        Running,
        Send?.Enabled ?? false, Send?.Stage ?? ChannelStage.Off, _pttDown, _mic?.LastPeakDb ?? -120, Send?.Player.BacklogSeconds ?? 0,
        Receive?.Enabled ?? false, Receive?.Stage ?? ChannelStage.Off, _source?.LastPeakDb ?? -120, Receive?.Player.BacklogSeconds ?? 0,
        _holdOriginal, _usage.ToString(), _warning, _rawDown);

    /// <summary>到达预算后两个方向都暂停；界面上可以一键追加额度继续。</summary>
    public bool BudgetPaused { get; private set; }
    private bool _sendBeforePause, _recvBeforePause;

    private void OnUsageChanged()
    {
        if (!_usage.OverBudget || BudgetPaused) return;
        if (Send?.Enabled == true || Receive?.Enabled == true)
        {
            _sendBeforePause = Send?.Enabled == true;
            _recvBeforePause = Receive?.Enabled == true;
            BudgetPaused = true;
            if (Send != null) Send.Enabled = false;
            if (Receive != null) Receive.Enabled = false;
            Warn(T("已达到本次预算 ¥{0}，两个方向都已暂停（原声照常）。可以点“再加 ¥5 继续”。", _usage.BudgetYuan.ToString("F2")));
        }
    }

    public void ExtendBudget(double yuan)
    {
        _usage.ExtraBudgetYuan += yuan;
        ResumeIfBudgetAllows();
    }

    /// <summary>上限被调高（或改成不限）后，如果之前因为预算暂停了，就恢复。</summary>
    public void ResumeIfBudgetAllows()
    {
        if (!BudgetPaused || _usage.OverBudget) return;
        BudgetPaused = false;
        _warning = "";
        if (Send != null) Send.Enabled = _sendBeforePause;
        if (Receive != null) Receive.Enabled = _recvBeforePause;
        Log.Info(_usage.Unlimited ? "花费上限已改为不限，继续翻译" : $"花费上限现在是 ¥{_usage.BudgetYuan:F0}，继续翻译");
        StatusChanged?.Invoke();
    }

    private void DeviceLost(string what, Exception? ex, bool isSend)
    {
        if (!Running) return;
        if (isSend && Send != null) Send.Enabled = false;
        Warn(T("{0}已停止工作", T(what)) + (ex != null ? T("：") + ex.Message : "") + T("。") +
             (isSend ? T("发送已暂停，不会改用其他设备。") : T("中文播报已中断；如果原声也听不到，请把游戏语音输出改回耳机。")));
    }

    private void Warn(string msg)
    {
        _warning = msg;
        Log.Warn(msg);
        Subtitle?.Invoke(new SubtitleEvent("系统", 0, SubtitleKind.Error, msg, DateTime.Now));
        StatusChanged?.Invoke();
    }

    private T Track<T>(T d) where T : IDisposable { _disposables.Add(d); return d; }

    /// <summary>接收方向的短报点快查（没开时为 null）。卡片上反馈“翻错了”时用它删掉快取。</summary>
    public QuickTranslations? Quick { get; private set; }

    /// <summary>术语里的单词，加上报点表里的单词：队友单独喊出来也要播报（不当成不成句的单个词）。</summary>
    private IReadOnlySet<string> KeepSingleWordsForReceive()
    {
        var set = new HashSet<string>(_glossary.SingleWordTerms(Direction.EnToZh), StringComparer.OrdinalIgnoreCase);
        if (_cfg.Receive.QuickCallouts)
            foreach (var k in _glossary.Callouts.Keys.Where(k => !k.Contains(' '))) set.Add(k);
        return set;
    }

    private TranslationCache LoadTranslationCache()
    {
        var fingerprint = (_services.Translator as QwenTranslator)?.PromptFingerprint() ?? _services.Translator.GetType().Name;
        return new TranslationCache(Path.Combine(AppConfig.ConfigDirectory, "translation-cache.json"), fingerprint);
    }

    public void Stop()
    {
        Running = false;
        Quick?.Cache?.Save();
        Quick = null;
        _duckTimer?.Dispose();
        _duckTimer = null;
        _warmTimer?.Dispose();
        _warmTimer = null;
        try { Send?.Cancel("停止"); } catch { }
        try { Receive?.Cancel("停止"); } catch { }
        foreach (var d in Enumerable.Reverse(_disposables))
        {
            try { d.Dispose(); } catch (Exception ex) { Log.Warn("释放失败：" + ex.Message); }
        }
        _disposables.Clear();
        Send = null;
        Receive = null;
        Speakers = null;
        _mic = _source = null;
        StatusChanged?.Invoke();
    }

    /// <summary>某一句的识别音频（16 kHz 单声道，最近 60 句）。</summary>
    public float[]? RecentAudio(string channel, long id) => (channel == Send?.Name ? Send : channel == Receive?.Name ? Receive : null)?.RecentAudio(id);

    /// <summary>两个方向最近几句的识别音频，停止前留一份。</summary>
    public Dictionary<(string Channel, long Id), float[]> RecentAudioSnapshot()
    {
        var d = new Dictionary<(string, long), float[]>();
        foreach (var ch in new[] { Send, Receive })
            if (ch != null) foreach (var (id, a) in ch.RecentAudioSnapshot()) d[(ch.Name, id)] = a;
        return d;
    }

    /// <summary>边说边翻需要识别服务在按着键时就给出分句终稿：fun-asr 有服务端断句，qwen3-asr 这里关掉了服务端断句。</summary>
    public static bool SupportsStreamWhileHolding(string? asrModel) => string.IsNullOrWhiteSpace(asrModel) || asrModel.StartsWith("fun-asr", StringComparison.OrdinalIgnoreCase);

    public void Dispose() => Stop();
}
