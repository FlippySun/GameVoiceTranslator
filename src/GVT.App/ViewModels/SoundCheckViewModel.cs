using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Setup;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>
/// 试音向导：① 麦克风有没有声音；② 译音能不能送进虚拟麦克风；③ 队友的声音能不能进来、耳机听不听得到。
/// 每一步都是真的录、真的放，不花钱，也不经过翻译。
/// </summary>
public sealed partial class SoundCheckViewModel : ObservableObject
{
    private DispatcherTimer? _timer;
    private readonly bool[] _passed = new bool[3];
    private AppConfig _cfg = new();
    private int _run;
    private CaptureSource? _capture;
    private OutputMixer? _monitor;
    private LevelJudge _judge = new();
    private LevelJudge _game = new(goodDb: -45, quietDb: -50, needTicks: 6);
    private DateTime _since;
    /// <summary>正在放提示音（这段时间的声音是自己放的，不算游戏里的）。</summary>
    private bool _playing;
    private DateTime _playedUntil;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private int _step;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _deviceText = "";
    [ObservableProperty] private string _playText = "";
    [ObservableProperty] private bool _canPlay = true;
    /// <summary>两行结果：state 是 wait / ok / bad。</summary>
    [ObservableProperty] private SoundCheckLine _line1 = new("wait", "");
    [ObservableProperty] private SoundCheckLine? _line2;
    [ObservableProperty] private double _level = -120;
    [ObservableProperty] private IReadOnlyList<SoundCheckStep> _steps = [];
    [ObservableProperty] private string _nextText = "";
    [ObservableProperty] private bool _nextPrimary;

    /// <summary>关掉了（参数：三步是否都通过）。</summary>
    public event Action<bool>? Closed;

    public void Open(AppConfig cfg)
    {
        _cfg = cfg;
        Array.Clear(_passed);
        IsOpen = true;
        Go(0);
    }

    [RelayCommand]
    public void Close()
    {
        StopAudio();
        if (!IsOpen) return;
        IsOpen = false;
        Closed?.Invoke(_passed.All(p => p));
    }

    [RelayCommand] private void Back() => Go(Step - 1);
    [RelayCommand] private void Next() { if (Step == 2) Close(); else Go(Step + 1); }

    private void Go(int step)
    {
        StopAudio();
        Show(step);
        try
        {
            switch (step)
            {
                case 0:
                    OpenCapture(DeviceCatalog.FindCapture(_cfg.Send.MicDevice));
                    break;
                case 1:
                    if (SoundCheck.OtherEnd(OutName, wantCapture: true) is { } end) OpenCapture(DeviceCatalog.FindCapture(end));
                    break;
                default:
                    var hp = new OutputMixer(DeviceCatalog.FindRender(_cfg.Receive.HeadphoneDevice));
                    _monitor = hp;
                    var pass = new PassthroughProvider(hp.SampleRate, hp.Channels);
                    hp.AddInput(pass);
                    OpenCapture(DeviceCatalog.FindCapture(_cfg.Receive.SourceDevice), (s, d) => pass.Write(d, s.Channels, s.SampleRate));
                    hp.Start();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"试音第 {step + 1} 步打不开设备：{ex.Message}");
            StopAudio();
            Say(1, "bad", T("打不开设备：") + ex.Message);
            return;
        }
        _timer ??= NewTimer();
        _timer.Start();
    }

    private DispatcherTimer NewTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        t.Tick += (_, _) => OnTick();
        return t;
    }

    private void OpenCapture(NAudio.CoreAudioApi.MMDevice dev, Action<CaptureSource, float[]>? onData = null)
    {
        var src = new CaptureSource(dev);
        if (onData != null) src.Data += d => onData(src, d);
        _capture = src;
        src.Start();
    }

    private void StopAudio()
    {
        _run++;
        _timer?.Stop();
        _playing = false;
        _capture?.Dispose();
        _capture = null;
        _monitor?.Dispose();
        _monitor = null;
    }

    private string OutName => string.IsNullOrWhiteSpace(_cfg.Send.OutputDevice) ? DefaultDevices.DefaultName(isRender: true) ?? "" : _cfg.Send.OutputDevice;
    private string SourceName => string.IsNullOrWhiteSpace(_cfg.Receive.SourceDevice) ? DefaultDevices.DefaultName(isRender: false) ?? "" : _cfg.Receive.SourceDevice;
    private string MicName => string.IsNullOrWhiteSpace(_cfg.Send.MicDevice) ? DefaultDevices.DefaultName(isRender: false) ?? "" : _cfg.Send.MicDevice;
    private string HeadphoneName => string.IsNullOrWhiteSpace(_cfg.Receive.HeadphoneDevice) ? DefaultDevices.DefaultName(isRender: true) ?? "" : _cfg.Receive.HeadphoneDevice;

    /// <summary>显示某一步的文字（不碰设备）。</summary>
    private void Show(int step)
    {
        Step = step;
        _judge = step == 1 ? new LevelJudge(goodDb: -45, quietDb: -45, needTicks: 4) : new LevelJudge();
        _since = DateTime.UtcNow;
        _playedUntil = default;
        Level = -120;
        CanPlay = true;
        Line2 = null;
        switch (step)
        {
            case 0:
                Title = T("说句话试试");
                Description = T("用平时打游戏的音量说一句话，看下面的音量条动不动。");
                DeviceText = T("我的麦克风：{0}", MicName);
                PlayText = "";
                Say(1, "wait", T("等你说话…"));
                break;
            case 1:
                Title = T("译音能不能送进游戏");
                Description = T("向虚拟麦克风播放提示音进行检测，队友可能会听到。");
                DeviceText = T("译音发送到：{0}", OutName);
                PlayText = T("放一段提示音");
                Say(1, "wait", T("点上面的按钮开始"));
                break;
            default:
                Title = T("能不能听到队友");
                Description = T("先播放测试音确认耳机，再到游戏或语音软件里放一段语音。");
                DeviceText = T("队友声音来源：{0}", SourceName);
                PlayText = T("放一段测试音");
                Say(1, "wait", T("点上面的按钮，听耳机里有没有声音"));
                Say(2, "wait", T("在语音软件里点“试听扬声器”，或者让队友说句话…"));
                break;
        }
        UpdateSteps();
    }

    private void Say(int row, string state, string text)
    {
        if (row == 1) Line1 = new(state, text); else Line2 = new(state, text);
    }

    private void Pass(int step)
    {
        if (_passed[step]) return;
        _passed[step] = true;
        UpdateSteps();
    }

    private void UpdateSteps()
    {
        var names = new[] { T("麦克风"), T("译音发送"), T("队友声音") };
        Steps = names.Select((n, i) => new SoundCheckStep(n, _passed[i], i == Step)).ToList();
        NextText = Step == 2 ? T("完成") : _passed[Step] ? T("下一步") : T("跳过这步");
        NextPrimary = _passed[Step] || Step == 2;
    }

    private void OnTick()
    {
        float db = _capture?.LastPeakDb ?? -120;
        Level = db;
        var waited = DateTime.UtcNow - _since;
        switch (Step)
        {
            case 0:
                _judge.Push(db);
                if (_judge.Verdict == LevelVerdict.Good) { Say(1, "ok", T("能听到你的声音，音量合适")); Pass(0); }
                else if (_passed[0]) { }
                else if (_judge.Verdict == LevelVerdict.Quiet && waited.TotalSeconds > 4)
                    Say(1, "bad", T("音量偏小，可能影响识别。请调高麦克风音量或靠近一些。"));
                else if (waited.TotalSeconds > 6)
                    Say(1, "bad", T("未检测到声音。请检查耳机静音键和 Windows 麦克风权限，或换一个麦克风。"));
                break;
            case 1:
                if (_playing) _judge.Push(db);
                break;
            default:
                if (_playing || DateTime.UtcNow < _playedUntil) { if (_playing) _judge.Push(db); break; }
                _game.Push(db);
                if (_game.Verdict != LevelVerdict.Silent) { Say(2, "ok", T("收到游戏 / 语音软件的声音了")); Pass(2); }
                else if (!_passed[2] && waited.TotalSeconds > 12)
                    Say(2, "bad", T("未收到声音。请将游戏或语音软件的输出设备设为 {0} 后重试。", SoundCheck.OtherEnd(SourceName, wantCapture: false) ?? T("虚拟声卡的另一端")));
                break;
        }
    }

    [RelayCommand]
    private async Task PlayAsync()
    {
        int run = _run, step = Step;
        var target = step == 1 ? OutName : SoundCheck.OtherEnd(SourceName, wantCapture: false);
        if (target == null) { Say(1, "bad", T("无法自动测试该虚拟声卡，请直接在游戏里试听。")); return; }
        CanPlay = false;
        Say(1, "wait", T("正在放…"));
        _judge = new LevelJudge(goodDb: -45, quietDb: -45, needTicks: 4);
        _playing = true;
        string? error = null;
        try { await PlayChimeAsync(target); }
        catch (Exception ex) { error = ex.Message; Log.Warn("试音放提示音失败：" + ex.Message); }
        if (run != _run) return; // 已经换到别的步骤或关掉了
        _playing = false;
        _playedUntil = DateTime.UtcNow.AddMilliseconds(600);
        _game = new(goodDb: -45, quietDb: -50, needTicks: 6);
        CanPlay = true;
        bool heard = _judge.Verdict == LevelVerdict.Good;
        if (error != null) Say(1, "bad", T("放不出来：") + error);
        else if (step == 1)
        {
            if (heard) { Say(1, "ok", T("连接成功。请将游戏和语音软件的麦克风设为 {0}。", SoundCheck.OtherEnd(OutName, wantCapture: true) ?? "")); Pass(1); }
            else if (_capture == null) Say(1, "wait", T("已播放测试音。无法识别该虚拟声卡，请自行确认。"));
            else Say(1, "bad", T("另一端未收到。请在 Windows 音量合成器中确认 {0} 未静音；仍无效请重启电脑。", OutName));
        }
        else if (heard) Say(1, "ok", T("测试音已播放。如未听到，请检查“我的耳机”（当前：{0}）。", HeadphoneName));
        else Say(1, "bad", T("未收到测试音。请在 Windows 音量合成器中确认 {0} 未静音；仍无效请重启电脑。", target));
    }

    private static async Task PlayChimeAsync(string device)
    {
        const int rate = 48000;
        using var mixer = new OutputMixer(DeviceCatalog.FindRender(device));
        var player = new SpeechQueuePlayer(mixer.SampleRate, mixer.Channels, rate);
        mixer.AddInput(player);
        var slot = player.Enqueue(1, 0, "chime");
        player.Append(slot, SoundCheck.Chime(rate));
        player.Complete(slot);
        mixer.Start();
        var until = DateTime.UtcNow.AddSeconds(4);
        while (player.PendingCount > 0 && DateTime.UtcNow < until) await Task.Delay(40);
        await Task.Delay(250);
    }

    /// <summary>截图用：只显示某一步的样子，不打开设备。</summary>
    internal void ShowDemo(int step)
    {
        _cfg = new AppConfig();
        for (int i = 0; i < 3; i++) _passed[i] = i <= step && step < 2 || i < step;
        IsOpen = true;
        Show(step);
        Level = -14;
        if (step == 0) Say(1, "ok", T("能听到你的声音，音量合适"));
        if (step == 1) Say(1, "ok", T("连接成功。请将游戏和语音软件的麦克风设为 {0}。", EnvironmentCheck.SendCableCapture));
        if (step == 2) Say(2, "bad", T("未收到声音。请将游戏或语音软件的输出设备设为 {0} 后重试。", EnvironmentCheck.RecvCableRender));
    }
}

public sealed record SoundCheckLine(string State, string Text);
public sealed record SoundCheckStep(string Name, bool Passed, bool Current);
