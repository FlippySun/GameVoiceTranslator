using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Setup;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>“游戏 / 语音软件里这样设置”的一行。</summary>
public sealed record GuideStep(string Where, string Value);

/// <summary>“翻译风格”的三档。</summary>
public enum TranslationSpeed { Fast, Balanced, Natural }

/// <summary>
/// 设备与接入页。和原来一样：这里的选项在点“开始”、试音、检查 Key、换设备时才写进配置（<see cref="Apply"/>），
/// 翻译途中改了下次开始才生效；只有“双击取消”立即生效。
/// </summary>
public sealed partial class SetupViewModel : PageViewModel
{
    private const string ApiKeyUrl = "https://bailian.console.aliyun.com/cn-beijing/settings/api-key";
    private static readonly int[] HoldOptions = { 0, 300, 500, 1000, 1500 };

    private static readonly Dictionary<string, (string, string)[]> Guides = new()
    {
        ["MW4"] = new[]
        {
            ("设置 → 音频 → 麦克风输入设备", "CABLE Output (VB-Audio Virtual Cable)"),
            ("语音聊天输出设备", "Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)"),
            ("游戏音效设备", "保持你的耳机，不要改"),
            ("语音录制方式", "开放麦克风（按住说话由本软件负责）"),
            ("显示模式", "无边框全屏（否则看不到浮窗）"),
        },
        ["KOOK"] = new[]
        {
            ("语音设置 → 输入设备", "CABLE Output (VB-Audio Virtual Cable)"),
            ("输出设备", "Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)"),
            ("输入模式", "自由麦，手动调低灵敏度门限"),
            ("降噪 / 回声消除 / 自动增益", "全部关闭"),
        },
        ["Discord"] = new[]
        {
            ("语音与视频 → 输入设备", "CABLE Output (VB-Audio Virtual Cable)"),
            ("输出设备", "Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)"),
            ("输入模式", "语音激活，关闭“自动确定输入灵敏度”"),
            ("噪声抑制 / 回声消除 / 自动增益", "全部关闭"),
            ("衰减", "关掉"),
        },
    };

    private static string DefaultItem => T("（系统默认设备）");
    private static string NotFoundSuffix => T("（未找到）");

    public SetupViewModel(AppServices services) : base(services)
    {
        Loading = true;
        var c = S.Config;
        _gate = c.Send.Gate;
        _speed = c.DashScope.LlmModel switch
        {
            TranslationStyles.Fast => TranslationSpeed.Fast,
            TranslationStyles.Balanced => TranslationSpeed.Balanced,
            _ => TranslationSpeed.Natural,
        };
        _recvQwen3 = IsQwen3(c.Receive.AsrModel);
        _sendQwen3 = IsQwen3(c.Send.AsrModel);
        _streamWhileHolding = c.Send.StreamWhileHolding;
        _doubleTapCancel = c.Send.DoubleTapCancel;
        _holdMs = HoldOptions.OrderBy(v => Math.Abs(v - c.Send.HoldBeforeSendMs)).First();
        _speakerId = c.Receive.SpeakerId;
        Loading = false;
        ShowGuide();
    }

    /// <summary>换了设备（要马上写进配置、重新检查）。</summary>
    public event Action? DeviceEdited;
    /// <summary>设备列表重新检测过了。</summary>
    public event Action? DevicesRefreshed;
    public event Action? DoubleTapChanged;
    public event Action? KeySaved;
    public event Action? KeyStatusChanged;
    public event Action? SoundCheckRequested;
    public event Action? InstallRequested;

    private static bool IsQwen3(string? model) => model?.StartsWith("qwen3-asr", StringComparison.OrdinalIgnoreCase) == true;

    // ---------- API Key ----------

    [ObservableProperty] private bool _hasKey;
    [ObservableProperty] private string _keyStatusText = "";

    public void RefreshKeyStatus(bool? forceHas = null)
    {
        HasKey = forceHas ?? SecretStore.HasApiKey;
        KeyStatusText = HasKey ? T("已保存") : T("未设置");
        KeyStatusChanged?.Invoke();
    }

    /// <summary>保存输入框里的 Key（密码框不能绑定，由页面传进来）。</summary>
    public bool SaveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        SecretStore.SaveApiKey(key);
        RefreshKeyStatus();
        S.Shell.Toast(T("API Key 已加密保存，正在检查能不能用…"));
        KeySaved?.Invoke();
        return true;
    }

    [RelayCommand]
    private void CreateKey()
    {
        try { Process.Start(new ProcessStartInfo(ApiKeyUrl) { UseShellExecute = true }); }
        catch (Exception ex) { S.Shell.Toast(T("打不开浏览器：") + ex.Message); }
    }

    // ---------- 音频设备 ----------

    [ObservableProperty] private IReadOnlyList<string> _micList = [];
    [ObservableProperty] private IReadOnlyList<string> _sendOutList = [];
    [ObservableProperty] private IReadOnlyList<string> _sourceList = [];
    [ObservableProperty] private IReadOnlyList<string> _headphoneList = [];
    [ObservableProperty] private string? _mic;
    [ObservableProperty] private string? _sendOut;
    [ObservableProperty] private string? _source;
    [ObservableProperty] private string? _headphone;

    [ObservableProperty] private bool _cableAOk;
    [ObservableProperty] private string _cableAText = "";
    [ObservableProperty] private bool _cableBOk;
    [ObservableProperty] private string _cableBText = "";
    [ObservableProperty] private string _envMissingText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall), nameof(ShowRefresh))]
    private bool _envMissing;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall), nameof(ShowRefresh), nameof(CanInstall), nameof(InstallText))]
    private bool _installing;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallText))]
    private string _installStatus = "";

    public bool ShowInstall => EnvMissing || Installing;
    public bool ShowRefresh => !ShowInstall;
    public bool CanInstall => !Installing;
    public string InstallText => !Installing ? T("安装环境") : InstallStatus.Length > 0 ? InstallStatus : T("正在安装…");

    /// <summary>读一遍本机的音频设备，选中配置里指定的那几个，并检查虚拟声卡装没装。</summary>
    public void LoadDevices()
    {
        var was = Loading;
        Loading = true;
        try
        {
            var capture = DeviceCatalog.ListCapture();
            var render = DeviceCatalog.ListRender();
            var c = S.Config;
            Mic = SendOut = Source = Headphone = null;
            (MicList, var mic) = Fill(capture, c.Send.MicDevice);
            (SendOutList, var sendOut) = Fill(render, c.Send.OutputDevice);
            (SourceList, var source) = Fill(capture, c.Receive.SourceDevice);
            (HeadphoneList, var headphone) = Fill(render, c.Receive.HeadphoneDevice);
            (Mic, SendOut, Source, Headphone) = (mic, sendOut, source, headphone);
            UpdateEnvStatus(EnvironmentCheck.Drivers(render, capture));
        }
        catch (Exception ex)
        {
            Log.Error("读取设备失败：" + ex.Message);
        }
        finally { Loading = was; }
    }

    private static (IReadOnlyList<string>, string) Fill(IReadOnlyList<string> names, string configured)
    {
        var items = new List<string> { DefaultItem };
        items.AddRange(names);
        if (!string.IsNullOrWhiteSpace(configured) && !names.Any(n => n.Contains(configured, StringComparison.OrdinalIgnoreCase)))
            items.Add(configured + NotFoundSuffix);
        var selected = string.IsNullOrWhiteSpace(configured) ? DefaultItem
            : items.FirstOrDefault(n => n.Contains(configured, StringComparison.OrdinalIgnoreCase)) ?? DefaultItem;
        return (items, selected);
    }

    private static string Picked(string? s)
    {
        if (string.IsNullOrEmpty(s) || s == DefaultItem) return "";
        return s.EndsWith(NotFoundSuffix) ? s[..^NotFoundSuffix.Length] : s;
    }

    public void UpdateEnvStatus(EnvironmentCheck.DriverState d)
    {
        CableAOk = d.SendCable;
        CableAText = d.SendCable ? T("VB-CABLE（发送）已安装") : T("未检测到 VB-CABLE");
        CableBOk = d.RecvCable;
        CableBText = d.RecvCable ? T("Hi-Fi Cable（接收）已安装") : T("未检测到 Hi-Fi Cable");
        EnvMissing = !d.AllInstalled;
        if (!EnvMissing) return;
        var names = new List<string>();
        if (!d.SendCable) names.Add("VB-CABLE");
        if (!d.RecvCable) names.Add("Hi-Fi Cable");
        EnvMissingText = T("缺少虚拟声卡 {0}。点击“安装环境”一键安装（需联网和管理员授权）。", string.Join(T(" 和 "), names));
    }

    partial void OnMicChanged(string? value) => OnDeviceEdited(value);
    partial void OnSendOutChanged(string? value) => OnDeviceEdited(value);
    partial void OnSourceChanged(string? value) => OnDeviceEdited(value);
    partial void OnHeadphoneChanged(string? value) => OnDeviceEdited(value);

    private void OnDeviceEdited(string? value)
    {
        if (!Loading && !Installing && value != null) DeviceEdited?.Invoke();
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        LoadDevices();
        DevicesRefreshed?.Invoke();
        S.Shell.Toast(T("设备列表已刷新"));
    }

    [RelayCommand]
    private void SoundCheck() => SoundCheckRequested?.Invoke();

    [RelayCommand]
    private void InstallEnv() => InstallRequested?.Invoke();

    // ---------- 游戏 / 语音软件设置说明 ----------

    [ObservableProperty] private string _guide = "MW4";
    [ObservableProperty] private IReadOnlyList<GuideStep> _guideSteps = [];

    partial void OnGuideChanged(string value) => ShowGuide();

    private void ShowGuide() => GuideSteps = Guides[Guide].Select(t => new GuideStep(T(t.Item1), T(t.Item2))).ToList();

    // ---------- 翻译方式 ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamEnabled), nameof(StreamText))]
    private GateMode _gate;
    [ObservableProperty] private bool _streamWhileHolding;
    [ObservableProperty] private bool _doubleTapCancel;
    [ObservableProperty] private int _holdMs;
    [ObservableProperty] private TranslationSpeed _speed;
    [ObservableProperty] private bool _recvQwen3;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamEnabled), nameof(StreamText))]
    private bool _sendQwen3;
    [ObservableProperty] private bool _speakerId;

    /// <summary>边说边翻只在“按住说话 + Fun-ASR”时可用。</summary>
    public bool StreamEnabled => Gate == GateMode.PushToTalk && !SendQwen3;
    public string StreamText => Gate == GateMode.VoiceActivity ? T("边说边翻（语音激活本来就按停顿断句，不需要）")
        : SendQwen3 ? T("边说边翻（需要“识别我的中文”选 Fun-ASR）")
        : T("边说边翻：说完一个分句就先发给队友");

    partial void OnDoubleTapCancelChanged(bool value)
    {
        if (Loading) return;
        S.Config.Send.DoubleTapCancel = value;
        S.Config.Save();
        DoubleTapChanged?.Invoke();
    }

    /// <summary>页面上的选项改过、还没写进配置。</summary>
    public bool Edited { get; private set; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!Loading && e.PropertyName is nameof(Gate) or nameof(Speed) or nameof(RecvQwen3) or nameof(SendQwen3) or nameof(StreamWhileHolding) or nameof(HoldMs) or nameof(SpeakerId))
            Edited = true;
    }

    /// <summary>把这一页的选项写进配置并保存。</summary>
    public void Apply()
    {
        var c = S.Config;
        // 设备列表还没读出来（读取失败）时不动原来的设备设置
        if (MicList.Count > 0)
        {
            c.Send.MicDevice = Picked(Mic);
            c.Send.OutputDevice = Picked(SendOut);
            c.Receive.SourceDevice = Picked(Source);
            c.Receive.HeadphoneDevice = Picked(Headphone);
        }
        c.Send.Gate = Gate;
        c.DashScope.Translator = TranslatorKind.Llm;
        c.DashScope.LlmModel = Speed switch
        {
            TranslationSpeed.Fast => TranslationStyles.Fast,
            TranslationSpeed.Balanced => TranslationStyles.Balanced,
            _ => TranslationStyles.Natural,
        };
        c.Receive.AsrModel = RecvQwen3 ? "qwen3-asr-flash-realtime" : "fun-asr-realtime";
        c.Send.AsrModel = SendQwen3 ? "qwen3-asr-flash-realtime" : "fun-asr-realtime";
        c.Send.StreamWhileHolding = StreamWhileHolding;
        c.Send.DoubleTapCancel = DoubleTapCancel;
        c.Send.HoldBeforeSendMs = HoldMs;
        c.Receive.SpeakerId = SpeakerId;
        c.Save();
        Edited = false;
    }

    public override void RefreshLanguage()
    {
        LoadDevices();
        ShowGuide();
        RefreshKeyStatus();
        OnPropertyChanged(nameof(StreamText));
        OnPropertyChanged(nameof(InstallText));
    }
}
