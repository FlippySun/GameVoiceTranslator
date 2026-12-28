using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Language;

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
/// 发送：真实麦克风 → (按键/VAD) → 识别（我说的语言） → 翻译 → 合成（发给队友的语言） → 虚拟线 A（游戏里选它当麦克风）
/// 接收：虚拟线 B（游戏语音输出） → VAD → 识别 → 翻译（我听的语言） → 合成 ┐
///                              └→ 原声（可压低 / 临时放大） ──────────┴→ 耳机
/// 两边语种相同时不翻译：发送方向按键时原声直通队友，只记录识别出的文字。
/// 翻译出问题时发送侧保持静音，不会把原声放出去。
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
    /// <summary>原声直通的两个来源：“说原声”键，和“说的和发给队友的是同一种语言”时的按住说话键。</summary>
    private bool _rawByKey, _rawByTalk;
    /// <summary>语音激活模式下原声直通时，正在记录的这一段（16 kHz）。</summary>
    private List<float>? _originalSegment;
    private LanguageConfig Languages => _cfg.Languages;
    /// <summary>语音激活 + 原声直通：麦克风一直直接发给队友。</summary>
    private bool OriginalAlwaysOn => _sendVad != null && Languages.SendsOriginalVoice;
    /// <summary>耳机里的短提示音。</summary>
    private CueProvider? _cue;
    private Timer? _duckTimer;
    private Timer? _warmTimer;
    private volatile bool _pttDown;
    private readonly PushToTalkTaps _taps = new();
    private volatile bool _holdOriginal;
    private float _lastPan;

    // 设备断开后重新打开：和停止翻译互斥，避免停止后又打开设备
    private readonly object _deviceLock = new();
    private DeviceRecovery? _recovery;
    private ConnectionMonitor? _net;
    private bool _wasOffline;
    private FailureKind _wasBlocked;
    private readonly object _netLock = new();

    // 通道开没开 = 用户想要开 且 没到花费上限 且 设备在；各记各的，恢复时不会互相覆盖
    private readonly object _stateLock = new();
    private bool _sendWanted, _recvWanted;
    private readonly SortedDictionary<string, string> _warnings = new(StringComparer.Ordinal);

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
        _services.Charged += _usage.Add;
    }

    public void Start()
    {
        if (Running) return;
        try
        {
            _recovery = new DeviceRecovery();
            _recovery.StateChanged += ApplyEnabled;
            _recovery.Lost += OnDeviceLost;
            _recovery.Recovered += OnDeviceRecovered;
            _net = new ConnectionMonitor(ct => _services.ProbeAsync(ct));
            _net.Changed += OnConnectionChanged;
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
            Warn("setup-mic", T("“我的麦克风”是虚拟设备（{0}），请确认它不是游戏使用的虚拟线，以免回环。", micDev.FriendlyName));
        if (!DeviceCatalog.LooksVirtualCable(outDev.FriendlyName))
            Warn("setup-out", T("“{0}”不是虚拟声卡，翻译后的语音会直接在该设备播放。", outDev.FriendlyName));

        _sendOut = new OutputMixer(outDev);
        var player = new SpeechQueuePlayer(_sendOut.SampleRate, _sendOut.Channels, _services.TtsSampleRate)
        {
            Volume = c.OutputVolume,
            MaxSlotAgeSeconds = _cfg.Budget.MaxSlotAgeSeconds,
            KeepQueuedWhilePaused = true, // 按住说原声时暂停的译音，松开后一定发出去
        };
        // 原声通路：平时音量为 0，只有按住“说原声”键时才有声音
        _rawVoice = new PassthroughProvider(_sendOut.SampleRate, _sendOut.Channels, initialGain: 0f) { SoftLimit = true };
        void WireOut(OutputMixer m) { m.AddInput(player); m.AddInput(_rawVoice); }
        WireOut(_sendOut);
        Watch(_sendOut, "译音输出设备", isSend: true, () => _sendOut, m => _sendOut = m, WireOut);

        var outgoing = Languages.Outgoing;
        Send = new TranslationChannel(new ChannelOptions
        {
            Name = "发送",
            Direction = outgoing,
            AsrModel = c.AsrModel,
            AsrLanguageHint = Languages.Speak,
            AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(outgoing) : null,
            PreviewAsrModel = c.PreviewAsrModel,
            HoldBeforeSendMs = Math.Clamp(c.HoldBeforeSendMs, 0, 3000),
            PreviewHotwords = _cfg.DashScope.UseAsrHotwords ? _glossary.HotwordsFor(outgoing) : null,
            Tts = c.ToTts(_cfg.DashScope.TtsModel, Languages.Send),
            LeadInMs = c.LeadInMs,
            LeadInLevel = c.LeadInLevel,
            SaveAudioDir = _cfg.Debug.SaveUtteranceAudio ? Path.Combine(Log.LogDirectory, "utterances") : null,
            AsrBackupAfterMs = _cfg.DashScope.AsrBackupAfterMs,
            MtBackupAfterMs = _cfg.DashScope.MtBackupAfterMs,
            TtsBackupAfterMs = _cfg.DashScope.TtsBackupAfterMs,
            // 边说边翻：只在按住说话、并且用 fun-asr（能在按着键时给出分句终稿）时生效
            StreamSentences = c.StreamWhileHolding && c.Gate == GateMode.PushToTalk && SupportsStreamWhileHolding(c.AsrModel),
            Urgency = new UrgencyMeter(),
            MatchTone = c.UrgentTone,
            Emotion = c.Emotion,
        }, _services, player, _usage) { Enabled = c.Enabled };
        _sendWanted = c.Enabled;
        Wire(Send);
        AttachVocabulary(Send, outgoing, c.AsrModel);
        Send.Translated += _echo.AddOutgoing;

        _mic = new CaptureSource(micDev);
        _preRoll = new PreRollBuffer(16 * c.PreRollMs);
        if (c.Gate == GateMode.VoiceActivity)
        {
            var vad = Track(VoiceDetectorFactory.Create(_cfg.Vad, _baseDir, Log.Warn));
            _sendVad = new VadSegmenter(vad, _cfg.Vad);
            _sendVad.SpeechStart += pre =>
            {
                // 原声直通时只分段记录，不翻译
                if (Languages.SendsOriginalVoice) _originalSegment = new List<float>(pre);
                else Send.BeginUtterance(pre);
            };
            _sendVad.SpeechAudio += a =>
            {
                if (_originalSegment is { } segment) { if (segment.Count < 16000 * 120) segment.AddRange(a); }
                else Send.PushAudio(a);
            };
            _sendVad.SpeechEnd += () =>
            {
                if (Interlocked.Exchange(ref _originalSegment, null) is { } segment) RecordOriginalSegment(segment.ToArray());
                else Send.EndUtterance();
            };
            Log.Info($"发送侧使用语音激活（{vad.Name}）");
        }
        void WireMic(CaptureSource s) { _micDown = new MonoDownmixer(s.SampleRate, s.Channels); s.Data += d => OnMicData(s, d); }
        WireMic(_mic);
        Watch(_mic, "我的麦克风", isSend: true, () => _mic, s => _mic = s, WireMic);

        if (OriginalAlwaysOn) _rawVoice.TargetGain = c.RawVoiceVolume;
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
            throw new InvalidOperationException(T("“我的耳机”指向虚拟设备 {0}，请改为实际耳机，以免回环。", hpDev.FriendlyName));
        if (string.Equals(srcDev.FriendlyName, _mic?.DeviceName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("“队友声音来源”和“我的麦克风”是同一个设备，会把自己的话当成队友的话翻译。"));

        _hpOut = new OutputMixer(hpDev);
        _passthrough = new PassthroughProvider(_hpOut.SampleRate, _hpOut.Channels, initialGain: OriginalGain(false));
        var player = new SpeechQueuePlayer(_hpOut.SampleRate, _hpOut.Channels, _services.TtsSampleRate)
        {
            Volume = c.TranslationVolume,
            MaxSlotAgeSeconds = _cfg.Budget.MaxSlotAgeSeconds,
        };
        _cue = new CueProvider(_hpOut.SampleRate, _hpOut.Channels);
        void WireHp(OutputMixer m) { m.AddInput(_passthrough); m.AddInput(player); m.AddInput(_cue); }
        WireHp(_hpOut);
        Watch(_hpOut, "我的耳机", isSend: false, () => _hpOut, m => _hpOut = m, WireHp);

        Speakers = c.SpeakerId ? CreateSpeakerTracker(c) : null;
        var incoming = Languages.Incoming;
        Receive = new TranslationChannel(new ChannelOptions
        {
            Name = "接收",
            Incoming = true,
            Direction = incoming,
            AsrModel = c.AsrModel,
            // qwen3-asr 不指定语种：让它自己判断，队友里有人说别的语言时原样识别出来
            AsrLanguageHint = DetectsLanguage(c.AsrModel) ? null : Languages.Mate,
            CheckMainLanguage = c.AsrEnglishCheck && DetectsLanguage(c.AsrModel),
            AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(incoming) : null,
            Tts = c.ToTts(_cfg.DashScope.TtsModel, Languages.Hear),
            FollowPan = c.FollowSourcePan,
            SkipIfAlreadyTarget = true,
            FilterBackchannel = c.SkipBackchannel,
            SaveAudioDir = _cfg.Debug.SaveUtteranceAudio ? Path.Combine(Log.LogDirectory, "utterances") : null,
            LowConfidencePrefix = c.PrefixFor(Languages.Hear),
            AsrBackupAfterMs = _cfg.DashScope.AsrBackupAfterMs,
            MtBackupAfterMs = _cfg.DashScope.MtBackupAfterMs,
            TtsBackupAfterMs = _cfg.DashScope.TtsBackupAfterMs,
            KeepSingleWords = KeepSingleWordsForReceive(),
            Speakers = Speakers,
            VoiceForSpeaker = VoiceForSpeaker,
            CatchUp = c.SpeedUpWhenBehind,
            AddressedToMe = c.AlertWhenAsked ? IsAddressedToMe : null,
            Speculate = c.SpeculativeTranslate,
            Drafts = c.DraftSubtitles,
            MaxSpeculations = c.MaxSpeculationsPerUtterance,
            Quick = Quick = c.QuickCallouts ? new QuickTranslations(_glossary, LoadTranslationCache()) { Direction = incoming } : null,
            ClipCache = c.QuickCallouts ? new SpeechClipCache() : null,
        }, _services, player, _usage) { Enabled = c.Enabled };
        _recvWanted = c.Enabled;
        Wire(Receive);
        AttachVocabulary(Receive, incoming, c.AsrModel);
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

        _source = new CaptureSource(srcDev);
        void WireSource(CaptureSource s) { _srcDown = new MonoDownmixer(s.SampleRate, s.Channels); s.Data += d => OnSourceData(s, d); }
        WireSource(_source);
        Watch(_source, "队友声音来源", isSend: false, () => _source, s => _source = s, WireSource);

        _hpOut.Start();
        _source.Start();
        Log.Info($"接收：{srcDev.FriendlyName} → {hpDev.FriendlyName}（VAD：{vad.Name}）");
    }

    // ---------- 设备断开与重新打开 ----------

    /// <summary>设备自己停了就登记，等它回来再重新打开（wire 把声音接到新打开的设备上）。</summary>
    private void Watch(OutputMixer first, string name, bool isSend, Func<OutputMixer?> get, Action<OutputMixer?> set, Action<OutputMixer> wire)
        => Watch(first, name, isSend, render: true, first.DeviceId, first.DeviceName, get, set, wire,
            d => new OutputMixer(d), m => m.Start(), (m, h) => m.Stopped += h);

    private void Watch(CaptureSource first, string name, bool isSend, Func<CaptureSource?> get, Action<CaptureSource?> set, Action<CaptureSource> wire)
        => Watch(first, name, isSend, render: false, first.DeviceId, first.DeviceName, get, set, wire,
            d => new CaptureSource(d), s => s.Start(), (s, h) => s.Stopped += h);

    private void Watch<TDev>(TDev first, string name, bool isSend, bool render, string id, string friendlyName,
        Func<TDev?> get, Action<TDev?> set, Action<TDev> wire, Func<NAudio.CoreAudioApi.MMDevice, TDev> open, Action<TDev> start,
        Action<TDev, Action<Exception?>> onStopped) where TDev : class, IDisposable
    {
        DeviceRecovery.Slot slot = null!;
        void Hook(TDev dev) => onStopped(dev, ex =>
        {
            // 主动停止翻译、或者是已经换掉的旧设备补发的通知：不管
            if (!Running || !ReferenceEquals(get(), dev)) return;
            Log.Warn($"{name}（{friendlyName}）已停止工作：{ex?.Message ?? "没有给出原因"}");
            _recovery?.MarkLost(slot);
        });
        slot = _recovery!.Add(name, isSend, () =>
        {
            lock (_deviceLock)
            {
                if (!Running) return false;
                if (get() is { } old)
                {
                    set(null);
                    try { old.Dispose(); } catch (Exception ex) { Log.Warn($"释放{name}失败：{ex.Message}"); }
                }
                if (DeviceCatalog.FindAgain(render, id, friendlyName) is not { } found) return false;
                var dev = open(found);
                try
                {
                    wire(dev);
                    Hook(dev);
                    set(dev);
                    start(dev);
                }
                catch
                {
                    set(null);
                    dev.Dispose();
                    throw;
                }
                return true;
            }
        });
        Hook(first);
    }

    private void OnDeviceLost(DeviceRecovery.Slot s)
        => Warn("device-" + s.Name, T("{0}断开了，", T(s.Name)) + (s.IsSend
            ? T("发送已暂停。接回来会自动继续，不会改用别的设备。")
            : T("播报已暂停。接回来会自动继续，不会改用别的设备。")));

    private void OnDeviceRecovered(DeviceRecovery.Slot s, bool announced)
    {
        Log.Info($"{s.Name}已重新打开");
        ClearWarning("device-" + s.Name);
        if (announced) Info(T("{0}已接回，自动继续", T(s.Name)));
    }

    // ---------- 断网、Key 失效 ----------

    private void OnConnectionChanged()
    {
        if (_net is not { } net) return;
        bool back = false, solved = false;
        // 状态可能连着变几次：拿锁后按最新的状态处理，和上次一样就不重复提示
        lock (_netLock)
        {
            if (!Running) return;
            bool offline = net.Offline;
            if (offline != _wasOffline)
            {
                _wasOffline = offline;
                if (offline) Warn("net", T("网络断开了，翻译暂停（原声照常）。网络恢复后会自动继续。"));
                else { ClearWarning("net"); back = true; }
            }
            var blocked = net.Blocked;
            if (blocked != _wasBlocked)
            {
                _wasBlocked = blocked;
                if (blocked != FailureKind.None) Warn("service", ServiceFailure.Title(blocked) + T("。") + ServiceFailure.Advice(blocked));
                else { ClearWarning("service"); solved = true; }
            }
        }
        if (back)
        {
            Info(T("网络恢复了，继续翻译"));
            _ = _services.WarmUpAsync();
        }
        if (solved) Info(T("服务恢复正常，继续翻译"));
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
        var hear = Languages.Hear;
        var fallback = Receive?.Options.Tts ?? r.ToTts(_cfg.DashScope.TtsModel, hear);
        var voices = r.SpeakerVoicesFor(hear);
        if (speaker == null || !r.PerSpeakerVoices || voices.Count == 0) return fallback;
        var id = voices[GVT.Core.Speakers.SpeakerTracker.IndexOf(speaker) % voices.Count];
        return string.IsNullOrWhiteSpace(id) ? fallback : VoiceCatalog.Resolve(id, r.TtsRate, r.Style, r.CustomInstruction, _cfg.DashScope.TtsModel, hear);
    }

    /// <summary>
    /// 翻译进行中改了术语或换了术语包：重新准备识别热词（显示用的识别下一句就用上，翻译用的热词表几秒后建好再用上）、
    /// 单独喊出来也要播报的词。翻译本身读的是同一份术语，本来就立即生效。
    /// </summary>
    public void RefreshTerms()
    {
        if (!Running) return;
        if (Receive is { } rc) rc.Options.KeepSingleWords = KeepSingleWordsForReceive();
        if (_cfg.DashScope.UseGlossaryAsAsrContext)
        {
            if (Send is { } sc) sc.Options.AsrContext = _glossary.AsrContextFor(Languages.Outgoing);
            if (Receive is { } rr) rr.Options.AsrContext = _glossary.AsrContextFor(Languages.Incoming);
        }
        if (!_cfg.DashScope.UseAsrHotwords) return;
        if (Send is { } s)
        {
            s.Options.PreviewHotwords = _glossary.HotwordsFor(Languages.Outgoing);
            AttachVocabulary(s, Languages.Outgoing, _cfg.Send.AsrModel);
        }
        if (Receive is { } r) AttachVocabulary(r, Languages.Incoming, _cfg.Receive.AsrModel);
    }

    /// <summary>后台准备识别热词表（按原话语种），建好后从下一句开始生效；失败就不用热词。只给 fun-asr 用（qwen3-asr 不支持热词表）。</summary>
    private void AttachVocabulary(TranslationChannel ch, Direction dir, string? model)
    {
        ch.Options.AsrVocabularyId = null;
        if (!_cfg.DashScope.UseAsrHotwords) return;
        if (!string.IsNullOrWhiteSpace(model) && !model.StartsWith("fun-asr", StringComparison.OrdinalIgnoreCase)) return;
        var words = _glossary.HotwordsFor(dir);
        if (words.Count == 0) return;
        _ = Task.Run(async () =>
        {
            var id = await _services.EnsureVocabularyAsync(words, dir.From).ConfigureAwait(false);
            // 等的时候又换了包或语种：这份是旧的，别盖掉新的
            if (id != null && ch.Options.Direction == dir && SameWords(words, _glossary.HotwordsFor(dir))) ch.Options.AsrVocabularyId = id;
        });
    }

    private static bool DetectsLanguage(string? asrModel) => Qwen3AsrRealtimeSession.Handles(asrModel) || Qwen3AsrFlashSession.Handles(asrModel);

    /// <summary>设置里的语种改了：丢掉正在处理的句子，两个方向按新语种重新设置，下一句生效。</summary>
    public void ApplyLanguages()
    {
        if (!Running) return;
        lock (_pttLock) _pttDown = false;
        SetRawVoice(talk: false);
        _sendVad?.ForceEnd();
        _recvVad?.ForceEnd();
        Send?.Cancel("切换语种", quietIfIdle: true);
        Receive?.Cancel("切换语种", quietIfIdle: true);
        if (Send is { } s)
        {
            var dir = Languages.Outgoing;
            s.Options.Direction = dir;
            s.Options.AsrLanguageHint = dir.From;
            s.Options.AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(dir) : null;
            s.Options.PreviewHotwords = _cfg.DashScope.UseAsrHotwords ? _glossary.HotwordsFor(dir) : null;
            AttachVocabulary(s, dir, _cfg.Send.AsrModel);
        }
        if (Receive is { } r)
        {
            var c = _cfg.Receive;
            var dir = Languages.Incoming;
            r.Options.Direction = dir;
            r.Options.AsrLanguageHint = DetectsLanguage(c.AsrModel) ? null : dir.From;
            r.Options.AsrContext = _cfg.DashScope.UseGlossaryAsAsrContext ? _glossary.AsrContextFor(dir) : null;
            r.Options.LowConfidencePrefix = c.PrefixFor(dir.To);
            r.Options.KeepSingleWords = KeepSingleWordsForReceive();
            r.Options.Quick = Quick = Quick == null ? null : new QuickTranslations(_glossary, Quick.Cache) { Direction = dir };
            AttachVocabulary(r, dir, c.AsrModel);
        }
        ApplyVoiceSettings();
        if (_rawVoice != null && OriginalAlwaysOn) _rawVoice.TargetGain = _cfg.Send.RawVoiceVolume;
        Log.Info($"语种：我说 {Languages.Speak} → 队友听 {Languages.Send}；队友说 {Languages.Mate} → 我听 {Languages.Hear}");
        StatusChanged?.Invoke();
    }

    private static bool SameWords(Dictionary<string, int> a, Dictionary<string, int> b)
        => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var w) && w == x.Value);

    private void Wire(TranslationChannel ch)
    {
        ch.Subtitle += e => Subtitle?.Invoke(e);
        ch.Completed += r => { _csv.Append(r); Latency?.Invoke(r); };
        ch.StageChanged += _ => StatusChanged?.Invoke();
        ch.AudioReady += (id, audio) => UtteranceAudio?.Invoke(ch.Name, id, audio);
        var net = _net!;
        ch.IsOffline = () => net.Offline;
        ch.Failed = ex => net.Report(ch.Name, ex);
        ch.Succeeded = () => net.ReportOk(ch.Name);
    }

    // ---------- 音频回调（采集线程） ----------

    private void OnMicData(CaptureSource mic, float[] samples)
    {
        // 按住说原声：原声直接进虚拟麦克风，这段不送去识别翻译
        if (_rawDown)
        {
            SendRawVoice(mic, samples);
            return;
        }
        // 语音激活 + 原声直通：麦克风一直发给队友（停止发送时除外），另外分段记录识别出的文字
        if (OriginalAlwaysOn)
        {
            if (!SendWanted) return;
            SendRawVoice(mic, samples);
            var mono = _micDown!.Process(samples, out _);
            if (mono.Length > 0) _sendVad!.Push(mono);
            return;
        }
        // 麦克风音量只从明确在说话的时段里量（语音激活模式没有按键，靠音量门限筛）
        if (_pttDown || _sendVad != null) _micLevel.Push(samples, mic.Channels, mic.SampleRate);
        var m = _micDown!.Process(samples, out _);
        if (m.Length == 0) return;
        if (_sendVad != null) { _sendVad.Push(m); return; }
        lock (_pttLock)
        {
            if (_pttDown) Send?.PushAudio(m);
            else _preRoll!.Push(m);
        }
    }

    private void OnSourceData(CaptureSource source, float[] samples)
    {
        _passthrough?.Write(samples, source.Channels, source.SampleRate);
        var m = _srcDown!.Process(samples, out var pan);
        _lastPan = pan;
        if (m.Length > 0 && Receive?.Enabled == true) _recvVad!.Push(m);
    }

    // ---------- 快捷键动作 ----------

    /// <summary>在耳机里放一个短提示音（不会发给队友）。</summary>
    public void PlayCue(Cue cue) => _cue?.Play(cue);

    public void PushToTalk(bool down)
    {
        if (Send == null || _sendVad != null) return;
        // 说的和发给队友的是同一种语言：按住就是原声直通（停止发送时不通）
        if (Languages.SendsOriginalVoice || _rawByTalk)
        {
            SetRawVoice(talk: down && SendWanted && Languages.SendsOriginalVoice);
            return;
        }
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

    private readonly SpeechLevel _micLevel = new(-26);
    private readonly VoiceLeveler _leveler = new();
    private readonly object _rawLock = new();
    private List<float>? _rawSent; // 这次按住实际发出去的原声（单声道，最多 120 秒），松开后记一笔
    private long _rawFrames;

    /// <summary>采集线程：平衡音量后写进虚拟麦克风。</summary>
    private void SendRawVoice(CaptureSource mic, float[] samples)
    {
        _micLevel.Push(samples, mic.Channels, mic.SampleRate);
        var player = Send?.Player;
        float match = player == null ? 1f : RawMatch(player.Level.Rms, _micLevel.Rms, player.Volume);
        lock (_rawLock)
        {
            var voice = _leveler.Process(samples, mic.Channels, mic.SampleRate, _micLevel.Rms, match);
            _rawVoice?.Write(voice, mic.Channels, mic.SampleRate);
            _rawFrames += voice.Length / mic.Channels;
            if (_rawSent == null || _rawSent.Count >= mic.SampleRate * 120) return;
            for (int i = 0; i < voice.Length; i += mic.Channels) _rawSent.Add(voice[i]);
        }
    }

    /// <summary>
    /// 原声要乘多少倍才和译音一样响：比较两边说话部分的音量（耳麦录音通常比合成的译音轻不少），再乘“队友听到的音量”。
    /// 音量放在范围限制外面，调到多少原声都跟译音一起变。
    /// </summary>
    internal static float RawMatch(float ttsRms, float micRms, float volume) => Math.Clamp(ttsRms / micRms, 0.5f, 10f) * volume;

    /// <summary>把刚发出的原声交给发送通道记一笔（识别文字在后台做，不挡按键）。</summary>
    private void RecordRawVoice(TranslationChannel send, float[] sent, int rate)
    {
        bool recognize = !BudgetPaused;
        _ = Task.Run(() =>
        {
            try
            {
                var audio16k = new MonoDownmixer(rate, 1).Process(sent, out _);
                var playback = new LinearResampler(MonoDownmixer.TargetRate, TtsSampleRate, 1).Process(audio16k);
                return send.RecordRawVoice(audio16k, playback, recognize);
            }
            catch (Exception ex)
            {
                Log.Warn("记录原声失败：" + ex.Message);
                return Task.CompletedTask;
            }
        });
    }

    /// <summary>
    /// 按住说原声：按住期间麦克风原声直接发给队友（不翻译），还没播完的译音先暂停、松开后接着播。松开后把这段识别成文字记一笔。
    /// 和“按住说话”同时按着时原声优先，这段声音不送去翻译。发送用 F8 停止时照样有效（这是用户明确的主动操作）。
    /// </summary>
    public void HoldRawVoice(bool down) => SetRawVoice(key: down);

    private bool SendWanted { get { lock (_stateLock) return _sendWanted; } }

    /// <summary>两个原声来源任一按着就直通；都松开时结束这一段。</summary>
    private void SetRawVoice(bool? key = null, bool? talk = null)
    {
        if (!Running || _rawVoice == null) return;
        _rawByKey = key ?? _rawByKey;
        _rawByTalk = talk ?? _rawByTalk;
        bool down = _rawByKey || _rawByTalk;
        if (_rawDown == down) return;
        float[]? sent = null;
        double seconds = 0;
        int rate = _mic?.SampleRate ?? 48000;
        lock (_rawLock)
        {
            if (down)
            {
                _leveler.Reset();
                _rawFrames = 0;
                _rawSent = new List<float>();
                // 松开后不把音量归零：缓冲里还有几十毫秒没放完，归零会吃掉最后一个字；之后没有数据写入，本来就没声音
                _rawVoice.TargetGain = _cfg.Send.RawVoiceVolume;
            }
            else
            {
                (sent, _rawSent) = (_rawSent?.ToArray(), null);
                seconds = _rawFrames / (double)rate;
            }
            _rawDown = down;
        }
        if (Send != null) Send.Player.Paused = down;
        if (sent is { Length: > 0 } && seconds >= 0.5 && Send is { } send) RecordRawVoice(send, sent, rate); // 不到半秒当误触
        Log.Info(down ? "原声直通队友"
            : $"原声结束（送出 {seconds:F1} 秒；麦克风 {20 * Math.Log10(_micLevel.Rms):F0} dBFS，译音 {20 * Math.Log10(Send?.Player.Level.Rms ?? 1):F0} dBFS）");
        StatusChanged?.Invoke();
    }

    /// <summary>语音激活 + 原声直通时分出的一段：识别成文字记一笔。</summary>
    private void RecordOriginalSegment(float[] audio16k)
    {
        if (Send is not { } send || !SendWanted || audio16k.Length < 16000 / 2) return;
        bool recognize = !BudgetPaused;
        _ = Task.Run(() =>
        {
            var playback = new LinearResampler(MonoDownmixer.TargetRate, TtsSampleRate, 1).Process(audio16k);
            return send.RecordRawVoice(audio16k, playback, recognize);
        });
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
        // 原声直通不花钱，到花费上限时也能开关
        if (Send == null || !Languages.SendsOriginalVoice && BlockedByBudget()) return;
        lock (_pttLock) _pttDown = false;
        SetRawVoice(talk: false);
        bool on;
        lock (_stateLock) on = _sendWanted = !_sendWanted;
        ApplyEnabled();
        Log.Info(on ? "发送已恢复" : "发送已停止（虚拟麦克风静音）");
        if (_recovery?.IsDown(isSend: true) == true)
            Info(on ? T("设备还没接回来，接回后会自动继续发送") : T("已停止发送，设备接回后也不会自动继续"));
    }

    public void ToggleReceive()
    {
        if (Receive == null || BlockedByBudget()) return;
        bool on;
        lock (_stateLock) on = _recvWanted = !_recvWanted;
        ApplyEnabled();
        _recvVad?.ForceEnd();
        Log.Info(on ? "播报已恢复" : "播报已停止（原声照常）");
        if (_recovery?.IsDown(isSend: false) == true)
            Info(on ? T("设备还没接回来，接回后会自动继续播报") : T("已停止播报，设备接回后也不会自动继续"));
    }

    /// <summary>用户有没有开着发送 / 播报（设备断开时通道暂时停着，但开关仍然是开的）。</summary>
    public bool SendOn { get { lock (_stateLock) return _sendWanted && !BudgetPaused; } }
    public bool ReceiveOn { get { lock (_stateLock) return _recvWanted && !BudgetPaused; } }

    /// <summary>到花费上限时按开关键没用，要先加额度：提示一声，不改用户原来的开关。</summary>
    private bool BlockedByBudget()
    {
        if (!BudgetPaused) return false;
        Info(T("已到花费上限，点主页上的“再加 ¥5 继续”就能恢复"));
        StatusChanged?.Invoke(); // 界面上的开关拨回原位
        return true;
    }

    private void ApplyEnabled()
    {
        lock (_stateLock)
        {
            if (Send != null) Send.Enabled = _sendWanted && !BudgetPaused && _recovery?.IsDown(isSend: true) != true;
            if (Receive != null) Receive.Enabled = _recvWanted && !BudgetPaused && _recovery?.IsDown(isSend: false) != true;
        }
        StatusChanged?.Invoke();
    }

    /// <summary>按住时暂停播报、原声放大；松开恢复。</summary>
    public void HoldOriginal(bool down)
    {
        _holdOriginal = down;
        if (Receive != null) Receive.Player.Paused = down;
        StatusChanged?.Invoke();
    }

    /// <summary>在自己耳机里重播上一句播报（不会发给队友）。</summary>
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
        if (Send != null)
        {
            Send.Options.Tts = _cfg.Send.ToTts(_cfg.DashScope.TtsModel, Languages.Send);
            Send.Options.MatchTone = _cfg.Send.UrgentTone;
            Send.Options.Emotion = _cfg.Send.Emotion;
        }
        if (Receive != null) Receive.Options.Tts = _cfg.Receive.ToTts(_cfg.DashScope.TtsModel, Languages.Hear);
    }

    public void SetCatchUp(bool on)
    {
        if (Receive != null) Receive.Options.CatchUp = on;
    }

    public void SetDraftSubtitles(bool on)
    {
        if (Receive != null) Receive.Options.Drafts = on;
    }

    private bool IsAddressedToMe(string said) => AddressedToMe.Check(said, PlayerNames.Mine(_glossary.Entries, Languages.Mate));

    public void SetAskedAlert(bool on)
    {
        if (Receive != null) Receive.Options.AddressedToMe = on ? IsAddressedToMe : null;
    }

    public void SetListenMode(ReceiveListenMode mode)
    {
        _cfg.Receive.ListenMode = mode;
        StatusChanged?.Invoke();
    }

    /// <summary>两个音量滑块拖动后调用，正在播的声音立刻跟上（队友原声由下面的压低定时器带上新值）。</summary>
    public void ApplyVolumes()
    {
        if (Send != null) Send.Player.Volume = _cfg.Send.OutputVolume;
        if (Receive != null) Receive.Player.Volume = _cfg.Receive.TranslationVolume;
    }

    private float OriginalGain(bool ttsActive) => ListenGain(ttsActive) * _cfg.Receive.TranslationVolume;

    private float ListenGain(bool ttsActive)
    {
        var c = _cfg.Receive;
        // 断网、Key 失效时没有译音可听，原声恢复正常音量
        if (_holdOriginal || Receive is { Enabled: false } || _net is { Offline: true } or { Blocked: not FailureKind.None }) return 1f;
        var gain = c.ListenMode switch
        {
            ReceiveListenMode.Both => ttsActive ? c.OriginalGainBothDucked : c.OriginalGainBoth,
            _ => ttsActive ? c.OriginalGainTranslationFirstDucked : c.OriginalGainTranslationFirst,
        };
        // 队友说的就是我要听的语言：平时原声就是内容，不压低；播报别人（说别的语言）的译音时照常压低
        return !ttsActive && Languages.Mate == Languages.Hear ? 1f : gain;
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
        _holdOriginal, _usage.ToString(), WarningText(), _rawDown);

    private string WarningText() { lock (_warnings) return string.Join("\n", _warnings.Values); }

    /// <summary>到达预算后两个方向都暂停；界面上可以一键追加额度继续。</summary>
    public bool BudgetPaused { get; private set; }

    private void OnUsageChanged()
    {
        if (!_usage.OverBudget || BudgetPaused) return;
        if (Send?.Enabled == true || Receive?.Enabled == true)
        {
            BudgetPaused = true;
            ApplyEnabled();
            Warn("budget", T("已达到本次上限 ¥{0}，翻译已暂停，原声不受影响。可点“再加 ¥5 继续”。", _usage.BudgetYuan.ToString("F2")));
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
        ClearWarning("budget");
        ApplyEnabled();
        Log.Info(_usage.Unlimited ? "花费上限已改为不限，继续翻译" : $"花费上限现在是 ¥{_usage.BudgetYuan:F0}，继续翻译");
    }

    /// <summary>给用户一条普通提示（不是故障）。</summary>
    private void Info(string msg)
    {
        Log.Info(msg);
        Subtitle?.Invoke(new SubtitleEvent("系统", 0, SubtitleKind.Info, msg, DateTime.Now));
    }

    private void ClearWarning(string key)
    {
        lock (_warnings) if (!_warnings.Remove(key)) return;
        StatusChanged?.Invoke();
    }

    /// <summary>主页上持续显示的警告：每个 key 一条，问题解决时用 ClearWarning 去掉。</summary>
    private void Warn(string key, string msg)
    {
        lock (_warnings) _warnings[key] = msg;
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
        var set = new HashSet<string>(_glossary.SingleWordTerms(Languages.Incoming), StringComparer.OrdinalIgnoreCase);
        if (_cfg.Receive.QuickCallouts)
            foreach (var k in _glossary.CalloutsFor(Languages.Incoming).Keys.Where(k => !k.Contains(' '))) set.Add(k);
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
        _recovery?.Dispose();
        _net?.Dispose();
        try { Send?.Cancel("停止"); } catch { }
        try { Receive?.Cancel("停止"); } catch { }
        // 正在重新打开设备的话等它做完，再一起关掉
        lock (_deviceLock)
        {
            foreach (var d in new IDisposable?[] { _source, _hpOut, _mic, _sendOut }.Concat(Enumerable.Reverse(_disposables)))
            {
                try { d?.Dispose(); } catch (Exception ex) { Log.Warn("释放失败：" + ex.Message); }
            }
            _disposables.Clear();
            _mic = _source = null;
            _sendOut = _hpOut = null;
        }
        lock (_warnings) _warnings.Clear();
        Send = null;
        Receive = null;
        Speakers = null;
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
