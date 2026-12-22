using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Setup;

using static GVT.Core.Localization.Loc;

namespace GVT.App.Views;

/// <summary>
/// 试音向导：① 麦克风有没有声音；② 译音能不能送进虚拟麦克风；③ 队友的声音能不能进来、耳机听不听得到。
/// 每一步都是真的录、真的放，不花钱，也不经过翻译。
/// </summary>
public partial class SoundCheckDialog : UserControl
{
    private const string Wait = "\uE823", Ok = "\uE73E", Bad = "\uE7BA";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly bool[] _passed = new bool[3];
    private AppConfig _cfg = new();
    private int _step, _run;
    private CaptureSource? _capture;
    private OutputMixer? _monitor;
    private LevelJudge _judge = new();
    private DateTime _since;
    /// <summary>正在放提示音（这段时间的声音是自己放的，不算游戏里的）。</summary>
    private bool _playing;
    private DateTime _playedUntil;

    /// <summary>关掉了（参数：三步是否都通过）。</summary>
    public event Action<bool>? Closed;

    public SoundCheckDialog()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => OnTick();
    }

    public void Open(AppConfig cfg)
    {
        _cfg = cfg;
        Array.Clear(_passed);
        Visibility = Visibility.Visible;
        Go(0);
    }

    public void Close()
    {
        StopAudio();
        if (Visibility != Visibility.Visible) return;
        Visibility = Visibility.Collapsed;
        Closed?.Invoke(_passed.All(p => p));
    }

    private void Go(int step)
    {
        StopAudio();
        _step = step;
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
            Say(1, Bad, T("打不开设备：") + ex.Message);
            return;
        }
        _timer.Start();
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
        _timer.Stop();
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
        _judge = step == 1 ? new LevelJudge(goodDb: -45, quietDb: -45, needTicks: 4) : new LevelJudge();
        _since = DateTime.UtcNow;
        _playedUntil = default;
        Meter.Accent = (Brush)FindResource(step == 2 ? "B.Mate" : "B.Me");
        Meter.Push(-120);
        BackBtn.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        PlayBtn.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        PlayBtn.IsEnabled = true;
        Row2.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        switch (step)
        {
            case 0:
                StepTitle.Text = T("说句话试试");
                StepDesc.Text = T("用平时打游戏的音量说一句话，看下面的音量条动不动。");
                DeviceText.Text = T("我的麦克风：{0}", MicName);
                Say(1, Wait, T("等你说话…"));
                break;
            case 1:
                StepTitle.Text = T("译音能不能送进游戏");
                StepDesc.Text = T("放一段提示音到虚拟麦克风，看另一端能不能收到。正在开黑的话，队友会听到这一声。");
                DeviceText.Text = T("英文译音发送到：{0}", OutName);
                PlayText.Text = T("放一段提示音");
                Say(1, Wait, T("点上面的按钮开始"));
                break;
            default:
                StepTitle.Text = T("能不能听到队友");
                StepDesc.Text = T("先放一段测试音，确认耳机能听到；再到游戏或语音软件里放一点语音，确认声音能进来。");
                DeviceText.Text = T("队友声音来源：{0}", SourceName);
                PlayText.Text = T("放一段测试音");
                Say(1, Wait, T("点上面的按钮，听耳机里有没有声音"));
                Say(2, Wait, T("在语音软件里点“试听扬声器”，或者让队友说句话…"));
                break;
        }
        UpdateSteps();
    }

    private void Say(int row, string glyph, string text)
    {
        var (icon, box) = row == 1 ? (Icon1, Text1) : (Icon2, Text2);
        icon.Text = glyph;
        icon.Foreground = (Brush)FindResource(glyph == Ok ? "B.Ok" : glyph == Bad ? "B.Warn" : "B.Text3");
        box.Text = text;
    }

    private void Pass(int step)
    {
        if (_passed[step]) return;
        _passed[step] = true;
        UpdateSteps();
    }

    private void UpdateSteps()
    {
        Steps.Children.Clear();
        var names = new[] { T("麦克风"), T("译音发送"), T("队友声音") };
        for (int i = 0; i < 3; i++)
        {
            var color = (Brush)FindResource(_passed[i] ? "B.Ok" : i == _step ? "B.Text" : "B.Text3");
            var label = new TextBlock { Text = names[i], Foreground = color, FontSize = 12.5, FontWeight = i == _step ? FontWeights.SemiBold : FontWeights.Normal };
            var mark = new TextBlock { Foreground = color, FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            if (_passed[i]) { mark.Text = Ok; mark.FontFamily = (FontFamily)FindResource("F.Icon"); } else mark.Text = (i + 1).ToString();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            row.Children.Add(mark);
            row.Children.Add(label);
            var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 6, 0, i == 2 ? 0 : 6, 0) };
            cell.Children.Add(row);
            cell.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = i == _step ? (Brush)FindResource(_passed[i] ? "B.Ok" : "B.Me") : _passed[i] ? (Brush)FindResource("B.OkSoft") : (Brush)FindResource("B.Surface3") });
            Steps.Children.Add(cell);
        }
        NextBtn.Content = _step == 2 ? T("完成") : _passed[_step] ? T("下一步") : T("跳过这步");
        NextBtn.Style = (Style)FindResource(_passed[_step] || _step == 2 ? "BtnPrimary" : "BtnBase");
    }

    private void OnTick()
    {
        float db = _capture?.LastPeakDb ?? -120;
        Meter.Push(db);
        var waited = DateTime.UtcNow - _since;
        switch (_step)
        {
            case 0:
                _judge.Push(db);
                if (_judge.Verdict == LevelVerdict.Good) { Say(1, Ok, T("能听到你的声音，音量合适")); Pass(0); }
                else if (_passed[0]) { }
                else if (_judge.Verdict == LevelVerdict.Quiet && waited.TotalSeconds > 4)
                    Say(1, Bad, T("能听到，但声音偏小，可能影响识别。把 Windows 声音设置里的麦克风音量调高，或者离麦克风近一点。"));
                else if (waited.TotalSeconds > 6)
                    Say(1, Bad, T("还没听到声音。看看耳机上的静音键；Windows 设置 → 隐私和安全性 → 麦克风 里要允许桌面应用使用；还不行就回到“音频设备”换一个麦克风。"));
                break;
            case 1:
                if (_playing) _judge.Push(db);
                break;
            default:
                if (_playing || DateTime.UtcNow < _playedUntil) { if (_playing) _judge.Push(db); break; }
                _game.Push(db);
                if (_game.Verdict != LevelVerdict.Silent) { Say(2, Ok, T("收到游戏 / 语音软件的声音了")); Pass(2); }
                else if (!_passed[2] && waited.TotalSeconds > 12)
                    Say(2, Bad, T("还没收到声音。把游戏或语音软件的“语音输出 / 扬声器”选成 {0}，再试听一次。", SoundCheck.OtherEnd(SourceName, wantCapture: false) ?? T("虚拟声卡的另一端")));
                break;
        }
    }

    private LevelJudge _game = new(goodDb: -45, quietDb: -50, needTicks: 6);

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        int run = _run, step = _step;
        var target = step == 1 ? OutName : SoundCheck.OtherEnd(SourceName, wantCapture: false);
        if (target == null) { Say(1, Bad, T("不认识这个虚拟声卡，没法自动放测试音。直接在游戏里试听就行。")); return; }
        PlayBtn.IsEnabled = false;
        Say(1, Wait, T("正在放…"));
        _judge = new LevelJudge(goodDb: -45, quietDb: -45, needTicks: 4);
        _playing = true;
        string? error = null;
        try { await PlayChimeAsync(target); }
        catch (Exception ex) { error = ex.Message; Log.Warn("试音放提示音失败：" + ex.Message); }
        if (run != _run) return; // 已经换到别的步骤或关掉了
        _playing = false;
        _playedUntil = DateTime.UtcNow.AddMilliseconds(600);
        _game = new(goodDb: -45, quietDb: -50, needTicks: 6);
        PlayBtn.IsEnabled = true;
        bool heard = _judge.Verdict == LevelVerdict.Good;
        if (error != null) Say(1, Bad, T("放不出来：") + error);
        else if (step == 1)
        {
            if (heard) { Say(1, Ok, T("通了。最后把游戏和语音软件的麦克风都选成 {0}，队友就能听到英文译音。", SoundCheck.OtherEnd(OutName, wantCapture: true) ?? "")); Pass(1); }
            else if (_capture == null) Say(1, Wait, T("已经放了一段，但不认识这个虚拟声卡，没法自动确认另一端收到没有。"));
            else Say(1, Bad, T("另一端没有收到。看看 Windows 音量合成器里 {0} 有没有被静音或调到 0，再试一次；还不行就重启电脑。", OutName));
        }
        else if (heard) Say(1, Ok, T("测试音已经送到耳机，听到了吗？没听到就检查“我的耳机”选得对不对（现在是 {0}）。", HeadphoneName));
        else Say(1, Bad, T("测试音没有从虚拟声卡传过来。看看 Windows 音量合成器里 {0} 有没有被静音，再试一次；还不行就重启电脑。", target));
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

    private void Back_Click(object sender, RoutedEventArgs e) => Go(_step - 1);
    private void Next_Click(object sender, RoutedEventArgs e) { if (_step == 2) Close(); else Go(_step + 1); }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>截图用：只显示某一步的样子，不打开设备。</summary>
    internal void ShowDemo(int step)
    {
        _cfg = new AppConfig();
        for (int i = 0; i < 3; i++) _passed[i] = i <= step && step < 2 || i < step;
        _step = step;
        Visibility = Visibility.Visible;
        Show(step);
        Meter.Push(-14);
        if (step == 0) Say(1, Ok, T("能听到你的声音，音量合适"));
        if (step == 1) Say(1, Ok, T("通了。最后把游戏和语音软件的麦克风都选成 {0}，队友就能听到英文译音。", EnvironmentCheck.SendCableCapture));
        if (step == 2) Say(2, Bad, T("还没收到声音。把游戏或语音软件的“语音输出 / 扬声器”选成 {0}，再试听一次。", EnvironmentCheck.RecvCableRender));
    }
}
