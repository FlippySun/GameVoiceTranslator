using System.Text.Json;
using System.Text.Json.Serialization;
using GVT.Core.Language;

namespace GVT.Core.Config;

/// <summary>
/// 全部可调参数。首次运行时写到 %APPDATA%\GameVoiceTranslator\config.json，之后以该文件为准。
/// 设备名按“包含该子串”匹配，留空表示 Windows 默认设备。
/// </summary>
public sealed class AppConfig
{
    public DashScopeConfig DashScope { get; set; } = new();
    /// <summary>四个语种（我说的、发给队友的、队友说的、我听的）。1.0.x 的配置没有这一段，默认就是原来的中→英、英→中。</summary>
    public LanguageConfig Languages { get; set; } = new();
    public SendConfig Send { get; set; } = new();
    public ReceiveConfig Receive { get; set; } = new();
    public HotkeyConfig Hotkeys { get; set; } = new();
    public VadConfig Vad { get; set; } = new();
    public BudgetConfig Budget { get; set; } = new();
    public OverlayConfig Overlay { get; set; } = new();
    public DebugConfig Debug { get; set; } = new();
    public GeneralConfig General { get; set; } = new();
    /// <summary>设置升级到第几版（老配置文件没有这个字段 = 0）。见 Upgrade。</summary>
    public int SettingsRevision { get; set; }
    public const int CurrentSettingsRevision = 4;
    public TermsConfig Terms { get; set; } = new();
    public UpdateConfig Update { get; set; } = new();
    public SoundboardConfig Soundboard { get; set; } = new();
    /// <summary>试验功能（还在实测、默认不显示的）。</summary>
    public LabsConfig Labs { get; set; } = new();
    /// <summary>音色设计 / 声音复刻得到的自定义音色。</summary>
    public List<CustomVoiceConfig> CustomVoices { get; set; } = new();

    /// <summary>1.0.2 及以前的单文件词库（只在迁移到术语包时读取）；相对路径相对于配置目录。</summary>
    public string GlossaryFile { get; set; } = "glossary.json";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ConfigDirectory
    {
        get
        {
            // GVT_CONFIG_DIR：可选，指定配置目录（便携使用、测试、截图用）
            var custom = Environment.GetEnvironmentVariable("GVT_CONFIG_DIR");
            var dir = !string.IsNullOrWhiteSpace(custom) ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameVoiceTranslator");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DefaultPath => Path.Combine(ConfigDirectory, "config.json");

    public static AppConfig LoadOrCreate(string? path = null)
    {
        path ??= DefaultPath;
        // 文件坏了会自动用备份；备份也没有才从默认设置开始（见 SafeFile）
        if (SafeFile.ReadJson<AppConfig>(path, JsonOptions, Salvage) is { } cfg)
        {
            cfg.FillMissingSections();
            cfg.Hotkeys.ResolveNewDefaults();
            cfg.Upgrade();
            cfg.Save(path); // 补齐新版本增加的字段
            return cfg;
        }
        var created = new AppConfig { SettingsRevision = CurrentSettingsRevision };
        created.Languages = LanguageConfig.DefaultsFor(GVT.Core.Localization.Loc.SystemDefault());
        created.Update.SeenVersion = GVT.Core.Maintenance.UpdateChecker.CurrentVersion.ToString(3); // 新装的用户不弹“新功能”
        created.Save(path);
        return created;
    }

    /// <summary>
    /// 配置文件允许手改：格式没坏、只是某几项的值填错了（例如数字写成文字），只把那几项去掉用默认值，其余保留。
    /// 整个文件都读不出来时返回 null（改用备份）。
    /// </summary>
    private static AppConfig? Salvage(string text)
    {
        System.Text.Json.Nodes.JsonNode? root;
        try { root = System.Text.Json.Nodes.JsonNode.Parse(text, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException) { return null; }
        if (root is not System.Text.Json.Nodes.JsonObject) return null;
        for (int i = 0; i < 30; i++)
        {
            try { return root.Deserialize<AppConfig>(JsonOptions); }
            catch (JsonException ex)
            {
                if (ex.Path == null || !RemoveAt(root, ex.Path)) return null;
                GVT.Core.Pipeline.Log.Warn($"设置里的 {ex.Path} 填错了，恢复默认");
            }
        }
        return null;

        static bool RemoveAt(System.Text.Json.Nodes.JsonNode node, string path)
        {
            var steps = System.Text.RegularExpressions.Regex.Matches(path, @"\.([^.\[\]]+)|\[(\d+)\]");
            for (int i = 0; i < steps.Count; i++)
            {
                bool last = i == steps.Count - 1;
                if (steps[i].Groups[1].Success)
                {
                    if (node is not System.Text.Json.Nodes.JsonObject o) return false;
                    var name = steps[i].Groups[1].Value;
                    if (last) return o.Remove(name);
                    if (o[name] is not { } next) return false;
                    node = next;
                }
                else
                {
                    var at = int.Parse(steps[i].Groups[2].Value);
                    if (node is not System.Text.Json.Nodes.JsonArray a || at >= a.Count) return false;
                    if (last) { a.RemoveAt(at); return true; }
                    if (a[at] is not { } next) return false;
                    node = next;
                }
            }
            return false;
        }
    }

    /// <summary>某一整段写成了 null（手改或别的工具写坏）：用默认的那一段，免得后面到处报空引用。</summary>
    private void FillMissingSections()
    {
        var def = new AppConfig();
        foreach (var p in typeof(AppConfig).GetProperties().Where(p => p is { CanRead: true, CanWrite: true } && !p.PropertyType.IsValueType && p.GetIndexParameters().Length == 0))
            if (p.GetValue(this) == null) p.SetValue(this, p.GetValue(def));
    }

    /// <summary>老版本的设置升级一次（每一步只做一次，用户之后再改的照常保留）。</summary>
    public void Upgrade()
    {
        if (SettingsRevision < 1)
        {
            // 1.0.6：翻译改成“像母语玩家说话”的新规则，大家先用“自然”档（qwen3.8-flash）；
            // 机器翻译（qwen-mt）跟不了新规则，设置页不再提供，用它的也换到“自然”档
            DashScope.Translator = TranslatorKind.Llm;
            DashScope.LlmModel = TranslationStyles.Natural;
        }
        if (SettingsRevision < 2)
        {
            // 1.0.7：单价改成按实际用的模型查表。以前自动写进来的默认价清掉，自己改过的留着
            Budget.AsrYuanPerSecond = Auto(Budget.AsrYuanPerSecond, 0.00033);
            Budget.TtsYuanPer10kChars = Auto(Budget.TtsYuanPer10kChars, 1.0);
            Budget.MtYuanPerMInputTokens = Auto(Budget.MtYuanPerMInputTokens, 0.7, 0.8);
            Budget.MtYuanPerMOutputTokens = Auto(Budget.MtYuanPerMOutputTokens, 1.95, 2.7);
            Budget.AsrYuanPerMInputTokens = Auto(Budget.AsrYuanPerMInputTokens, 6.0);
            Budget.AsrYuanPerMOutputTokens = Auto(Budget.AsrYuanPerMOutputTokens, 4.5);

            static double Auto(double v, params double[] oldDefaults) => oldDefaults.Contains(v) ? 0 : v;
        }
        if (SettingsRevision < 3)
        {
            // 1.0.9：个人音色默认用高保真版。录过高保真版、却还停在（或记着）经典版的换过去一次
            var best = CustomVoices.FirstOrDefault(v => v.IsClone && v.SampleVersion >= 2 && !string.IsNullOrWhiteSpace(v.Id));
            if (best != null)
            {
                if (IsClassic(Send.Voice)) Send.Voice = best.Id;
                if (IsClassic(Send.CloneVoice)) Send.CloneVoice = best.Id;
            }

            bool IsClassic(string id) => CustomVoices.Any(v => v.IsClone && v.SampleVersion < 2 && string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
        }
        if (SettingsRevision < 4)
        {
            // 1.1.1：先翻的次数从 2 提到 4（两次常被还没出全的文字用掉，停顿后用得上的只有约四成）
            if (Receive.MaxSpeculationsPerUtterance == 2) Receive.MaxSpeculationsPerUtterance = 4;
        }
        SettingsRevision = CurrentSettingsRevision;
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public string ResolveGlossaryPath()
        => Path.IsPathRooted(GlossaryFile) ? GlossaryFile : Path.Combine(ConfigDirectory, GlossaryFile);
}

public sealed class DashScopeConfig
{
    /// <summary>可选：业务空间 ID。填写后使用专属域名 {id}.cn-beijing.maas.aliyuncs.com。</summary>
    public string WorkspaceId { get; set; } = "";
    public string Region { get; set; } = "cn-beijing";

    /// <summary>两个方向没有单独指定时用的识别模型（各方向见 Send.AsrModel / Receive.AsrModel）。</summary>
    public string AsrModel { get; set; } = "fun-asr-realtime";
    /// <summary>音色不在内置列表时使用的合成模型。</summary>
    public string TtsModel { get; set; } = "qwen-audio-3.1-tts-flash";
    public int TtsSampleRate { get; set; } = 48000;

    /// <summary>llm = 通用模型 + 规则提示词（默认，实测改口和主语更准）；mt = qwen-mt 专用翻译模型。</summary>
    public TranslatorKind Translator { get; set; } = TranslatorKind.Llm;
    public string MtModel { get; set; } = "qwen-mt-flash";
    /// <summary>翻译模型。设置页的三档翻译风格见 TranslationStyles，默认“自然”。</summary>
    public string LlmModel { get; set; } = TranslationStyles.Natural;

    public int RequestTimeoutMs { get; set; } = 8000;
    /// <summary>音频推完后等识别结果的上限。正常 0.3 秒内返回；超时就换新连接重试一次。</summary>
    public int AsrFinishTimeoutMs { get; set; } = 3500;
    /// <summary>
    /// 备用请求：识别结果、翻译、合成的第一段声音迟迟不来时，不干等超时，并行再发一份，谁先到用谁（0 = 不用）。
    /// 实测正常耗时：识别收尾 P95 约 0.3 秒，翻译 P95 约 1 秒，合成首包 P95 约 0.5 秒；偶尔一次会卡住好几秒。
    /// </summary>
    public int AsrBackupAfterMs { get; set; } = 1200;
    public int MtBackupAfterMs { get; set; } = 1800;
    public int TtsBackupAfterMs { get; set; } = 1200;
    /// <summary>把术语表作为识别上下文传给识别服务。实测听不清时模型会把术语表原样吐出来（“撤离，跑路，撤离点……”），默认关闭。</summary>
    public bool UseGlossaryAsAsrContext { get; set; } = false;
    /// <summary>把术语表里标了 Hotword 的游戏词做成识别热词表（只让发音相近时偏向正确写法，不会被吐出来）。</summary>
    public bool UseAsrHotwords { get; set; } = true;

    /// <summary>可选：直接指定 WebSocket 地址（如千问AI平台 wss://cn-beijing.maas.qianwenaiapi.com/api-ws/v1/inference）。</summary>
    public string WebSocketUrlOverride { get; set; } = "";
    /// <summary>可选：直接指定 OpenAI 兼容地址（含 /compatible-mode/v1 之类的前缀）。</summary>
    public string CompatibleBaseUrlOverride { get; set; } = "";

    [JsonIgnore]
    public string WebSocketUrl => !string.IsNullOrWhiteSpace(WebSocketUrlOverride) ? WebSocketUrlOverride : string.IsNullOrWhiteSpace(WorkspaceId)
        ? "wss://dashscope.aliyuncs.com/api-ws/v1/inference"
        : $"wss://{WorkspaceId}.{Region}.maas.aliyuncs.com/api-ws/v1/inference";

    /// <summary>DashScope 原生 HTTP 接口前缀（/api/v1），与 OpenAI 兼容地址同域名。</summary>
    [JsonIgnore]
    public string ApiBaseUrl => CompatibleBaseUrl.Replace("/compatible-mode/v1", "/api/v1");

    [JsonIgnore]
    public string CompatibleBaseUrl => !string.IsNullOrWhiteSpace(CompatibleBaseUrlOverride) ? CompatibleBaseUrlOverride : string.IsNullOrWhiteSpace(WorkspaceId)
        ? "https://dashscope.aliyuncs.com/compatible-mode/v1"
        : $"https://{WorkspaceId}.{Region}.maas.aliyuncs.com/compatible-mode/v1";
}

public sealed class DebugConfig
{
    /// <summary>把每句识别用的音频和识别结果存到 logs\utterances，用来对比、改进识别模型。只存在本机。</summary>
    public bool SaveUtteranceAudio { get; set; } = false;
    /// <summary>日志目录（日志、延迟表、识别录音）最多占用多少 MB，超过就从最旧的删起；0 = 不限。</summary>
    public int LogsMaxMb { get; set; } = 500;
}

public sealed class CustomVoiceConfig
{
    public string Id { get; set; } = "";
    public string Model { get; set; } = "qwen-audio-3.1-tts-flash";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Language { get; set; } = "en";
    /// <summary>design = 一句话描述设计的音色；clone = 用自己的录音复刻的（“个人音色”）。</summary>
    public string Kind { get; set; } = "design";
    /// <summary>录音方式的版本：0 = 念一段话（1.0.9 之前），2 = 像聊天那样分段说。</summary>
    public int SampleVersion { get; set; }
    /// <summary>复刻用的录音是什么语言（zh / en）。</summary>
    public string SampleLanguage { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
    /// <summary>复刻前用户勾选同意的时间和当时的软件版本。</summary>
    public DateTime? ConsentAt { get; set; }
    public string ConsentAppVersion { get; set; } = "";
    /// <summary>复刻音色用不了（被删、审核没过）时退回的系统音色。</summary>
    public string FallbackVoice { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsClone => Kind == "clone";
}

public enum TranslatorKind { Mt, Llm }

/// <summary>
/// 设置页的三档翻译风格（都用“像母语玩家说话”的规则，只是模型不同）。2026-12-21 用 40 句我说的中文 + 40 句队友的英文实测，两个模型盲评：
/// 快 = qwen-flash：约 0.45 秒，最便宜，但英译中偶尔会把意思说走样；
/// 均衡 = qwen3.7-flash：约 0.6 秒，价格和“快”差不多；
/// 自然 = qwen3.8-flash：约 0.75 秒，听起来最像真人，价格约为“快”的 4 倍（每千句不到 1 元）。
/// 更大的模型（qwen3.8-max、qwen4-max、qwen3.7-plus）和“先翻再润色”两步法都更慢，也没有更自然，所以不提供。
/// </summary>
public static class TranslationStyles
{
    public const string Fast = "qwen-flash";
    public const string Balanced = "qwen3.7-flash";
    public const string Natural = "qwen3.8-flash";
}

public enum GateMode { PushToTalk, VoiceActivity }

public enum ReceiveListenMode
{
    /// <summary>中文译音为主，原声压低。</summary>
    TranslationFirst,
    /// <summary>原声与译音都保留，译音播放时原声适度压低。</summary>
    Both,
}

internal static class VolumeRange
{
    public const float Max = 2f;
    public static float Clamp(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, Max) : 1f;
}

/// <summary>四个语种各自独立（zh / en / ja / ko）。要变成的语言和原话一样时不翻译：队友听原声，只记录文字。</summary>
/// <summary>四个语种设置中的哪一个。</summary>
public enum LanguageRole { Speak, Send, Mate, Hear }

public sealed class LanguageConfig
{
    private string _speak = Lang.Zh, _send = Lang.En, _mate = Lang.En, _hear = Lang.Zh;

    /// <summary>我说什么语言。</summary>
    public string Speak { get => _speak; set => _speak = Lang.Normalize(value, Lang.Zh); }
    /// <summary>发给队友什么语言。</summary>
    public string Send { get => _send; set => _send = Lang.Normalize(value, Lang.En); }
    /// <summary>队友主要说什么语言：每句仍自动判断，判断和它不一致时用它核对一遍。</summary>
    public string Mate { get => _mate; set => _mate = Lang.Normalize(value, Lang.En); }
    /// <summary>我想听什么语言。</summary>
    public string Hear { get => _hear; set => _hear = Lang.Normalize(value, Lang.Zh); }

    [JsonIgnore] public Direction Outgoing => new(Speak, Send);
    [JsonIgnore] public Direction Incoming => new(Mate, Hear);
    /// <summary>说的和发给队友的是同一种语言：按住说话时直接发原声。</summary>
    [JsonIgnore] public bool SendsOriginalVoice => Speak == Send;

    /// <summary>新装时的默认语种：我说、我听跟系统语言走，和队友之间用英语；系统是英语的默认对中文队友。</summary>
    public static LanguageConfig DefaultsFor(string system)
    {
        var mine = Lang.Normalize(system, Lang.En);
        var theirs = mine == Lang.En ? Lang.Zh : Lang.En;
        return new() { Speak = mine, Send = theirs, Mate = theirs, Hear = mine };
    }

    public string Get(LanguageRole role) => role switch { LanguageRole.Speak => Speak, LanguageRole.Send => Send, LanguageRole.Mate => Mate, _ => Hear };

    public void Set(LanguageRole role, string code)
    {
        switch (role)
        {
            case LanguageRole.Speak: Speak = code; break;
            case LanguageRole.Send: Send = code; break;
            case LanguageRole.Mate: Mate = code; break;
            default: Hear = code; break;
        }
    }
}

public sealed class SendConfig
{
    public bool Enabled { get; set; } = true;
    public string MicDevice { get; set; } = "";
    public string OutputDevice { get; set; } = "CABLE Input (VB-Audio Virtual Cable)";
    public GateMode Gate { get; set; } = GateMode.PushToTalk;
    /// <summary>松开后快速双击“按住说话”键：取消刚说的那句（还没播出去的部分）。点的这两下不录音。</summary>
    public bool DoubleTapCancel { get; set; } = true;
    /// <summary>发出前等一下（毫秒）：英文译音准备好后再等这么久才发给队友，留时间双击取消。0 = 不等。</summary>
    public int HoldBeforeSendMs { get; set; } = 500;
    /// <summary>边说边翻：按住说话期间，每说完一个完整分句就先翻译发给队友，剩下的继续听（只在按住说话 + Fun-ASR 时生效）。</summary>
    public bool StreamWhileHolding { get; set; }
    /// <summary>识别我说话的模型。实测 fun-asr-realtime（配游戏热词）在中文上最稳。</summary>
    public string AsrModel { get; set; } = "fun-asr-realtime";
    /// <summary>
    /// 说话过程中浮窗显示用的识别（另开一路，只用来显示，翻译仍用 AsrModel 的结果）。空 = 不另开，直接显示 AsrModel 的中间结果。
    /// 实测（1.0.6，60 句真实录音按真实语速回放）：fun-asr 的中间结果有 29% 的时刻整句明显不对，这个模型配“连续两次一致才算确认”降到 5%，且不再跳字。
    /// </summary>
    public string PreviewAsrModel { get; set; } = "qwen-audio-3.1-asr-flash-message";
    /// <summary>队友听到英文时用的音色。</summary>
    public string Voice { get; set; } = "Andy_v3.1";
    /// <summary>发给队友其他语言时各自选过的音色（语种 → 音色）。</summary>
    public Dictionary<string, string> LanguageVoices { get; set; } = new();
    /// <summary>个人音色上次用的版本（音色 ID，母语发音版带后缀）。换成别的声音再点回“个人音色”时还是它。</summary>
    public string CloneVoice { get; set; } = "";
    public VoiceStyle Style { get; set; } = VoiceStyle.Casual;
    /// <summary>自定义说话风格（自然语言），填写后覆盖 Style。</summary>
    public string CustomInstruction { get; set; } = "";
    public double TtsRate { get; set; } = 1.05;
    /// <summary>语气跟着你走：按住说话时喊得急（比你平时响很多，或又响又快），这句英文读得快一点、响一点。音色和内容不变。</summary>
    public bool UrgentTone { get; set; } = true;
    /// <summary>译音带情绪：激动、生气、慌张等时让队友听到的声音也带上（只有 qwen-audio 系列音色支持）。</summary>
    public bool Emotion { get; set; } = true;
    /// <summary>发给队友某种语言时用哪个音色。没单独选过时：个人音色会说各种语言就继续用自己的声音，否则用那种语言的默认音色。</summary>
    public string VoiceFor(string language)
    {
        if (language == Lang.En) return Voice;
        if (LanguageVoices.GetValueOrDefault(language) is { Length: > 0 } picked && VoiceCatalog.Speaks(picked, language)) return picked;
        if (VoiceCatalog.Find(Voice) is { IsClone: true } && VoiceCatalog.Speaks(Voice, language)) return VoiceCatalog.PlatformId(Voice);
        return VoiceCatalog.DefaultVoice(language);
    }

    public void SetVoice(string language, string voiceId)
    {
        if (language == Lang.En) Voice = voiceId;
        else LanguageVoices[language] = voiceId;
    }

    public TtsVoice ToTts(string fallbackModel, string language = Lang.En) => VoiceCatalog.Resolve(VoiceFor(language), TtsRate, Style, CustomInstruction, fallbackModel, language);
    /// <summary>队友听到的音量（0–2，1 = 原样）：英文译音和按住说的原声一起调。</summary>
    public float OutputVolume { get => _outputVolume; set => _outputVolume = VolumeRange.Clamp(value); }
    private float _outputVolume = 1.0f;
    /// <summary>只在原声上额外乘的倍数（界面上没有，平时保持 1，原声就和译音一样大）。</summary>
    public float RawVoiceVolume { get; set; } = 1.0f;
    /// <summary>按键开始前保留的音频（毫秒），防止吞掉第一个字。</summary>
    public int PreRollMs { get; set; } = 200;
    /// <summary>每段译音前垫一小段低电平噪声，帮助游戏的语音激活及时打开。0 = 关闭。</summary>
    public int LeadInMs { get; set; } = 0;
    public float LeadInLevel { get; set; } = 0.01f;
}

public sealed class ReceiveConfig
{
    public bool Enabled { get; set; } = true;
    public string SourceDevice { get; set; } = "Hi-Fi Cable Output (VB-Audio Hi-Fi Cable)";
    public string HeadphoneDevice { get; set; } = "";
    /// <summary>
    /// 识别队友说话的模型。qwen3-asr-flash-realtime 对口音、压缩过的游戏语音明显更准（2026-11-23 录音对比）；
    /// 用它时不指定语种、由模型自动判断，队友里有人说中文时会原样识别成中文（只显示不播报），不会被硬转成英文乱码。
    /// </summary>
    public string AsrModel { get; set; } = "qwen3-asr-flash-realtime";
    /// <summary>
    /// 自动判断语种常把口音重的英文认成中文或别的语言（2026-11-28 一天约 14% 的队友发言因此被当成“说中文”丢掉，包括 Three、Two、Ambush 这类报点）。
    /// 打开时同时开一路指定英文的识别，判断不是英文时用它核对。只对不指定语种的 qwen3-asr 有效。
    /// </summary>
    public bool AsrEnglishCheck { get; set; } = true;
    /// <summary>我听中文播报时用的音色。</summary>
    public string Voice { get; set; } = "longanyang_v3.1";
    /// <summary>听其他语言时各自选过的音色（语种 → 音色）。</summary>
    public Dictionary<string, string> LanguageVoices { get; set; } = new();
    public VoiceStyle Style { get; set; } = VoiceStyle.Casual;
    public string CustomInstruction { get; set; } = "";
    public double TtsRate { get; set; } = 1.15;

    public string VoiceFor(string language)
    {
        if (language == Lang.Zh) return Voice;
        if (LanguageVoices.GetValueOrDefault(language) is { Length: > 0 } picked && VoiceCatalog.Speaks(picked, language)) return picked;
        return VoiceCatalog.DefaultVoice(language);
    }

    public void SetVoice(string language, string voiceId)
    {
        if (language == Lang.Zh) Voice = voiceId;
        else LanguageVoices[language] = voiceId;
    }

    /// <summary>按队友 A、B、C、D 轮流用的音色。</summary>
    public IReadOnlyList<string> SpeakerVoicesFor(string language) => language == Lang.Zh ? SpeakerVoices
        : LanguageSpeakerVoices.GetValueOrDefault(language) is { Count: > 0 } list ? list : VoiceCatalog.DefaultSpeakerVoices(language);

    public void SetSpeakerVoices(string language, List<string> voices)
    {
        if (language == Lang.Zh) SpeakerVoices = voices;
        else LanguageSpeakerVoices[language] = voices;
    }

    public Dictionary<string, List<string>> LanguageSpeakerVoices { get; set; } = new();

    /// <summary>没把握时播报前加的话：中文用下面的设置，其他语言用各自的说法（设置留空 = 都不加）。</summary>
    public string PrefixFor(string language) => string.IsNullOrEmpty(LowConfidencePrefix) || language == Lang.Zh
        ? LowConfidencePrefix : Lang.Get(language).LowConfidencePrefix;

    public TtsVoice ToTts(string fallbackModel, string language = Lang.Zh) => VoiceCatalog.Resolve(VoiceFor(language), TtsRate, Style, CustomInstruction, fallbackModel, language);
    /// <summary>我听到的音量（0–2，1 = 原样）：队友原声和中文播报一起调。</summary>
    public float TranslationVolume { get => _translationVolume; set => _translationVolume = VolumeRange.Clamp(value); }
    private float _translationVolume = 1.0f;
    public ReceiveListenMode ListenMode { get; set; } = ReceiveListenMode.TranslationFirst;
    /// <summary>yeah / okay / yep 这类附和语气词和不成句的单个词只显示字幕，不播报。</summary>
    public bool SkipBackchannel { get; set; } = true;
    /// <summary>中文播报排队时，后面的句子读快一点，追上后恢复。</summary>
    public bool SpeedUpWhenBehind { get; set; } = true;
    /// <summary>队友叫我、问我、请我帮忙时，播报前响一声，浮窗高亮。</summary>
    public bool AlertWhenAsked { get; set; } = true;
    /// <summary>翻译模型没把握时在中文播报前加的提示。</summary>
    public string LowConfidencePrefix { get; set; } = "可能是，";

    /// <summary>推测翻译：队友停顿时先用识别的中间结果翻译，最终结果和它一样就直接用，省掉一次翻译的时间。</summary>
    public bool SpeculativeTranslate { get; set; } = true;
    /// <summary>停顿多久就先翻（毫秒），应小于 Vad.EndSilenceMs。</summary>
    public int SpeculateAfterSilenceMs { get; set; } = 200;
    /// <summary>一句话最多推测几次（停顿后中间结果又变了会再推测一次）。</summary>
    public int MaxSpeculationsPerUtterance { get; set; } = 4;
    /// <summary>边听边出中文：队友说长句时，不等说完就在浮窗上显示草稿译文（快档模型），说完后换成正式译文。</summary>
    public bool DraftSubtitles { get; set; } = true;
    /// <summary>短报点快查：三个词以内的常见报点直接查报点表、术语和本机快取，不调用翻译模型。</summary>
    public bool QuickCallouts { get; set; } = true;

    public float OriginalGainTranslationFirst { get; set; } = 0.35f;
    public float OriginalGainTranslationFirstDucked { get; set; } = 0.12f;
    public float OriginalGainBoth { get; set; } = 1.0f;
    public float OriginalGainBothDucked { get; set; } = 0.5f;

    /// <summary>把中文译音偏到原声所在的一侧（定向队伍语音）。</summary>
    public bool FollowSourcePan { get; set; } = true;

    /// <summary>与最近发出的英文相似度超过该值则视为回声（对方外放把我们的译音收了回来）。</summary>
    public double EchoSimilarityThreshold { get; set; } = 0.6;
    public int EchoWindowSeconds { get; set; } = 12;

    /// <summary>区分队友（试验）：本机声纹聚类，给队友的话标上“队友 A / B / C”。只在内存里，不上传。</summary>
    public bool SpeakerId { get; set; } = true;
    /// <summary>不同队友用不同的中文音色（下面按 A、B、C、D 的顺序）。</summary>
    public bool PerSpeakerVoices { get; set; } = false;
    public List<string> SpeakerVoices { get; set; } = new() { "longanyang_v3.1", "longhan_v3.1", "longanzhi_v3.1", "longhuohuo_v3.1" };
    /// <summary>和某个队友的平均声纹相似度不低于它才算同一个人（2026-12-04 用真实录音调定）。</summary>
    public float SpeakerThreshold { get; set; } = 0.35f;
    public string SpeakerModelPath { get; set; } = "models/speaker_campplus_zh_en.onnx";
}

public sealed class HotkeyConfig
{
    public string PushToTalk { get; set; } = "XButton2";
    public string CancelSentence { get; set; } = "F7";
    public string ToggleSend { get; set; } = "F8";
    public string HoldOriginal { get; set; } = "F9";
    public string ReplayLast { get; set; } = "F10";
    public string ToggleReceive { get; set; } = "F11";
    /// <summary>切换浮窗编辑模式（可拖动、调整大小）。</summary>
    public string OverlayEdit { get; set; } = "F6";
    /// <summary>按住说原声：麦克风原声直接发给队友，不识别、不翻译。</summary>
    public string HoldRawVoice { get; set; } = "XButton1";
    /// <summary>刚才那句不对：记下最近一句（和它的录音），停止后在复盘里处理。</summary>
    public string FlagLast { get; set; } = "F5";
    /// <summary>按住打开语音轮盘，滑动鼠标选一段、松手发送。默认不绑：游戏键位各不相同。</summary>
    public string SoundWheel { get; set; } = "";

    /// <summary>新加的快捷键默认值如果已经被别的动作占用（老用户自己绑过），新动作就先不绑，避免一个键触发两件事。</summary>
    public void ResolveNewDefaults()
    {
        var others = new List<string> { PushToTalk, CancelSentence, ToggleSend, HoldOriginal, ReplayLast, ToggleReceive, OverlayEdit };
        if (!string.IsNullOrEmpty(HoldRawVoice) && others.Contains(HoldRawVoice, StringComparer.OrdinalIgnoreCase)) HoldRawVoice = "";
        others.Add(HoldRawVoice);
        if (!string.IsNullOrEmpty(FlagLast) && others.Contains(FlagLast, StringComparer.OrdinalIgnoreCase)) FlagLast = "";
    }
}

public sealed class VadConfig
{
    public string SileroModelPath { get; set; } = "models/silero_vad.onnx";
    public float StartThreshold { get; set; } = 0.5f;
    public float EndThreshold { get; set; } = 0.35f;
    public int MinSpeechMs { get; set; } = 160;
    public int EndSilenceMs { get; set; } = 450;
    /// <summary>识别中间结果停在半截（the / of / to…）时，多等到这么久的静音才断句。</summary>
    public int UnfinishedEndSilenceMs { get; set; } = 1000;
    public int PreRollMs { get; set; } = 300;
    public int MaxUtteranceMs { get; set; } = 12000;
    /// <summary>Silero 不可用时的能量阈值（dBFS）。</summary>
    public float EnergyThresholdDb { get; set; } = -42f;
}

public sealed class BudgetConfig
{
    /// <summary>每次点“开始”后的花费上限（元）；0 = 不限。</summary>
    public double SessionBudgetYuan { get; set; } = 5.0;
    // 下面的单价：0 = 按实际用的模型查价目表（Pricing）；写了数字就一律按这个数字算（例如有自己的折扣价）
    public double AsrYuanPerSecond { get; set; }
    public double TtsYuanPer10kChars { get; set; }
    /// <summary>翻译（元/百万 token）。</summary>
    public double MtYuanPerMInputTokens { get; set; }
    public double MtYuanPerMOutputTokens { get; set; }
    /// <summary>按 token 收费的识别（元/百万 token）。</summary>
    public double AsrYuanPerMInputTokens { get; set; }
    public double AsrYuanPerMOutputTokens { get; set; }
    /// <summary>同一句最多重试次数（目前仅用于翻译 HTTP 请求）。</summary>
    public int MaxRetries { get; set; } = 1;
    /// <summary>排队超过该秒数仍未开始播放的译音会被丢弃。</summary>
    public double MaxSlotAgeSeconds { get; set; } = 10;
}

public sealed class OverlayConfig
{
    public bool Visible { get; set; } = true;
    public double Left { get; set; } = 40;
    public double Top { get; set; } = 220;
    public double Width { get; set; } = 560;
    public double FontSize { get; set; } = 18;
    public double Opacity { get; set; } = 0.85;
    public int MaxLines { get; set; } = 4;
    public double Height { get; set; } = 220;
    /// <summary>字幕在浮窗里停留多久后淡出（秒）。</summary>
    /// <summary>每条字幕停留多少秒后淡出；0 = 一直保留（直到被新字幕挤出浮窗）。</summary>
    public double HoldSeconds { get; set; } = 25;
    public bool ShowOriginal { get; set; } = true;
    /// <summary>“我说的”译文颜色（队友听到的英文）。</summary>
    public string MeTextColor { get; set; } = "#A6E6FF";
    /// <summary>“队友说的”译文颜色（我听到的中文）。</summary>
    public string MateTextColor { get; set; } = "#FFE2A8";
    /// <summary>原文（小字）颜色。</summary>
    public string OriginalTextColor { get; set; } = "#B8BEC9";
}

public enum CloseAction { Ask, MinimizeToTray, Exit }

public sealed class GeneralConfig
{
    /// <summary>点右上角关闭时：每次询问 / 最小化到托盘 / 彻底退出。</summary>
    public CloseAction CloseAction { get; set; } = CloseAction.Ask;
    /// <summary>第一次最小化到托盘时弹一次系统通知，告诉用户程序还在后台。</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>每次打开都以管理员身份运行：游戏以管理员身份运行时，快捷键在游戏里才收得到。</summary>
    public bool RunAsAdmin { get; set; }
    /// <summary>界面语言（zh / en）；空 = 还没选过，第一次打开时跟随 Windows 系统语言。</summary>
    public string Language { get; set; } = "";
    /// <summary>界面风格：glass（通透玻璃）/ aurora（深空流光）/ minimal（极简精密）。</summary>
    public string UiStyle { get; set; } = "glass";
    /// <summary>界面深浅色：dark / light。</summary>
    public string UiMode { get; set; } = "dark";
}

public sealed class TermsConfig
{
    /// <summary>当前游戏术语包 id。</summary>
    public string ActivePack { get; set; } = TermStore.DefaultPackId;
    /// <summary>看到正在玩哪个游戏，就自动换成那个游戏的术语包。</summary>
    public bool AutoSwitchPack { get; set; } = true;
    /// <summary>队友情况（英文，可空），写进识别和翻译的场景说明，如“Teammates are often Australian.”。</summary>
    public string TeammateNote { get; set; } = "";
}

public sealed class UpdateConfig
{
    /// <summary>启动时和之后每天检查一次 GitHub 上有没有新版本。</summary>
    public bool AutoCheck { get; set; } = true;
    /// <summary>用户点了“跳过这个版本”的版本号。</summary>
    public string SkippedVersion { get; set; } = "";
    public DateTime LastCheckUtc { get; set; }
    /// <summary>看过哪一版的“新功能”。空 = 1.0.8 及以前的老配置。</summary>
    public string SeenVersion { get; set; } = "";
}

/// <summary>语音包：点一下就把一段音频放给队友听（经虚拟麦克风）。</summary>
public sealed class SoundboardConfig
{
    /// <summary>放给队友的音量（0–1.5）。</summary>
    public float Volume { get; set; } = 1.0f;
    /// <summary>同时在自己耳机里播一遍，知道放了什么。</summary>
    public bool MonitorInHeadphones { get; set; } = true;
    /// <summary>放在轮盘上的语音（按格子顺序，最多 8 段）；null = 还没选过，用列表最前面的几段。</summary>
    public List<string>? WheelIds { get; set; }
}

/// <summary>试验功能开关。1.0.6 起“用我的声音”（声音复刻）直接显示，旧配置里的 VoiceClone 读取时忽略。</summary>
public sealed class LabsConfig
{
}
