using System.IO;
using System.Windows;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.App.Services;
using GVT.App.ViewModels;
using GVT.App.WebUi;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;
using GVT.Core.Pipeline;

namespace GVT.App;

/// <summary>
/// 主窗口：外壳（导航、提示、弹窗、托盘）和各页面之间的接线。
/// 界面是网页（src/GVT.Web），各页的状态和操作在 ViewModels/，两边通过 WebUi/Bridge 同步；翻译引擎的启停在 Services/EngineHost。
/// </summary>
public partial class MainWindow : Window, IShell
{
    private readonly AppConfig _cfg;
    private readonly TermStore _terms;
    private readonly AppServices _services;
    private readonly OverlayWindow _overlay;
    private readonly TimelineStore _timeline = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly EngineHost _host;
    private readonly HomeViewModel _homeVm;
    private readonly SetupViewModel _setupVm;
    private readonly OverlayViewModel _overlayVm;
    private readonly SettingsViewModel _settingsVm;
    private readonly DiagViewModel _diagVm;
    private readonly SessionViewModel _sessionVm;
    private readonly WhatsNewViewModel _whatsNewVm;
    private RawInputHotkeys? _hotkeys;
    /// <summary>每天的花费累计（翻译、检查、试听、重听都算）。</summary>
    private readonly UsageLedger _ledger;
    private readonly ShellViewModel _shell = new();
    private readonly SoundCheckViewModel _soundCheck = new();
    private readonly DataViewModel _data;

    public MainWindow(AppConfig cfg, TermStore terms)
    {
        InitializeComponent();
        _cfg = cfg;
        _terms = terms;
        _services = new AppServices(cfg, terms, this);
        _ledger = new UsageLedger(Path.Combine(AppConfig.ConfigDirectory, "usage.json"), cfg.Budget);
        Charge.Any += _ledger.Add;
        Closed += (_, _) => { Charge.Any -= _ledger.Add; _ledger.Dispose(); };
        _bridge = new Bridge(PostToWeb, Dispatcher);
        _data = new DataViewModel(_ledger, () => Log.LogDirectory);
        // 浮窗条目不再按条数截断：浮窗多高就显示多少，放不下的旧条目从顶上滚出去。这里只是防止无限增长
        _timeline.RecentMax = 40;
        SyncTimelineLanguages();
        _overlay = new OverlayWindow(cfg, _timeline);
        _feedback = new FeedbackStore(AppConfig.ConfigDirectory);
        _host = new EngineHost(cfg, Dispatcher);
        _host.Subtitle += ev => _timeline.Apply(ev);
        _host.Latency += OnLatency;
        _host.UtteranceAudio += (ch, id, audio, rate) => _timeline.AttachAudio(ch, id, audio, rate);

        _homeVm = new HomeViewModel(_services, _host, _timeline);
        _setupVm = new SetupViewModel(_services);
        _overlayVm = new OverlayViewModel(_services, _overlay);
        _settingsVm = new SettingsViewModel(_services, () => _host.Engine?.LatencyCsvPath);
        _diagVm = new DiagViewModel(_services, _feedback);
        _sessionVm = new SessionViewModel(_services, SummarizeSessionAsync);
        _whatsNewVm = new WhatsNewViewModel(_services);
        ConnectPages();
        InitShellState();

        Log.Line += line => Dispatcher.BeginInvoke(() => _diagVm.Append(line));
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        StateChanged += (_, _) =>
        {
            _shell.Maximized = WindowState == WindowState.Maximized;
            // 最大化时 WindowChrome 会让窗口超出屏幕边缘一点
            BorderThickness = _shell.Maximized ? new Thickness(7) : new Thickness(0);
        };
        _timer.Tick += (_, _) => RefreshStatus();
    }

    // =====================================================================
    // 初始化
    // =====================================================================

    /// <summary>接上页面 ViewModel 需要主窗口配合的事。</summary>
    private void ConnectPages()
    {
        _sessionVm.ReviewRequested += s => OpenReview(s.CsvPath, s.Start, s.Session);
        _settingsVm.WhatsNewRequested += _whatsNewVm.ShowLatest;

        _homeVm.PowerRequested += Power;
        _homeVm.ExtendBudgetRequested += ExtendBudget;
        _homeVm.TermsRequested += () => Navigate("terms");
        _homeVm.HistoryRequested += OpenHistory;
        _homeVm.PlayRequested += PlayClip;
        _homeVm.FeedbackRequested += OpenFeedback;
        _homeVm.SpeakerRequested += OpenSpeakerPopup;
        _homeVm.LanguagePicked += SetLanguageChoice;
        _homeVm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HomeViewModel.SideStatus)) UpdateSideStatus(); };

        // 换了设备马上记下并重新检查
        _setupVm.DeviceEdited += () => { _setupVm.Apply(); RecheckNotice(); };
        _setupVm.DevicesRefreshed += RecheckNotice;
        _setupVm.DoubleTapChanged += () => { _homeVm.Refresh(); _overlayVm.LoadHotkeys(); };
        _setupVm.KeySaved += () => _ = CheckNewKeyAsync();
        _setupVm.KeyStatusChanged += RecheckNotice;
        _setupVm.SoundCheckRequested += OpenSoundCheck;
        _setupVm.InstallRequested += () => _ = InstallEnvironmentAsync();

        _overlay.StyleChanged += () => Dispatcher.BeginInvoke(() => { _overlayVm.Sync(); _cfg.Save(); });
        _overlay.EditModeChanged += editing => Dispatcher.BeginInvoke(() => _overlayVm.OnEditModeChanged(editing));
        _overlayVm.HotkeysChanged += () => { _homeVm.Refresh(); _soundboardVm.RefreshWheel(); };
        _overlayVm.DraftSubtitlesChanged += on => _host.Engine?.SetDraftSubtitles(on);

        _settingsVm.AutoCheckEnabled += () => _ = AutoCheckUpdateAsync();
        _settingsVm.CheckUpdateRequested += () => _ = CheckUpdateAsync(manual: true);
        _settingsVm.RunAsAdminRequested += OfferRestartAsAdmin;
    }

    /// <summary>启动时的一步：出错只记日志（带上是哪一步），后面的照常进行。</summary>
    private static void Step(string name, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"启动时“{name}”出错，已跳过：{ex}"); }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 每一步单独兜底：某一步出错（例如 1.0.4 的托盘图标）只记日志，不能连带跳过后面的快捷键、状态刷新
        Step("API Key 状态", () => _setupVm.RefreshKeyStatus());
        Step("音频设备", _setupVm.LoadDevices);
        Step("声音", InitVoices);
        Step("术语", InitTerms);
        Step("更新检查", InitMaintenance);
        Step("反馈", InitFeedback);
        Step("赛后复盘", InitReview);
        Step("语音包", InitSoundboard);
        Step("说话人", InitSpeakers);
        Step("界面语言", InitLanguage);
        Step("托盘和提示", InitShell);
        Step("管理员权限检查", InitElevationCheck);
        Step("文件恢复提示", ShowRecoveries);
        Step("新功能", _whatsNewVm.ShowIfUpdated);
        Step("控制台", _homeVm.Refresh);
        Step("界面", InitWeb);

        try
        {
            _hotkeys = new RawInputHotkeys();
            _hotkeys.KeyChanged += OnKey;
        }
        catch (Exception ex)
        {
            Log.Error("快捷键初始化失败：" + ex.Message);
        }
        if (_cfg.Overlay.Visible) _overlay.Show();
        _timer.Start();

        // 调试截图用：--page voice / --demo
        var args = Environment.GetCommandLineArgs();
        var pi = Array.IndexOf(args, "--page");
        if (pi >= 0 && pi + 1 < args.Length)
            Navigate(args[pi + 1]);
        if (args.Contains("--demo")) FillDemo();
        if (args.Contains("--autostart")) _ = StartEngineAsync();
        var si = Array.IndexOf(args, "--shot");
        if (si >= 0 && si + 1 < args.Length) _ = ShootAllAsync(args[si + 1]).ContinueWith(t => { if (t.Exception != null) { File.WriteAllText(Path.Combine(args[si + 1], "error.txt"), t.Exception.ToString()); Dispatcher.Invoke(Close); } });
    }

    // =====================================================================
    // 导航与轻提示
    // =====================================================================

    private static readonly string[] Pages = ["home", "setup", "voice", "terms", "soundboard", "overlay", "data", "settings", "diag"];

    private void Navigate(string page)
    {
        _shell.Page = Pages.Contains(page) ? page : "home";
        if (_shell.Page == "terms") _termsVm?.OnShown();
        if (_shell.Page == "data") _ = _data.LoadAsync();
    }

    public void Toast(string text)
    {
        _shell.ToastText = text;
        _shell.ToastId++;
    }

    /// <summary>左下角的运行状态灯跟着控制台走。</summary>
    private void UpdateSideStatus()
    {
        _shell.Running = _homeVm.Running;
        _shell.SideStatus = _homeVm.SideStatus;
    }

    // =====================================================================
    // 启停
    // =====================================================================

    private void Power()
    {
        if (_host.Running) StopEngine();
        else if (_checking != null) _checking.Cancel();
        else _ = StartEngineAsync();
    }

    private async Task StartEngineAsync(bool skipCheck = false)
    {
        if (_host.Running || _checking != null) return;
        _soundCheck.Close(); // 试音占着设备
        _setupVm.Apply();
        // 开始前检查 API Key、虚拟声卡、设备选择，缺什么一次列出来
        if (!Preflight()) return;
        var key = SecretStore.GetApiKey()!;
        // 再真的试一遍 Key、余额、网络和选中的模型（约一秒）
        if (!skipCheck && !await CheckServiceAsync(key, starting: true)) return;
        if (_host.Running) return;
        _homeVm.Warning = "";
        _sessionVm.Close(); // 上一局的总结还开着：收起来
        try
        {
            _timeline.NewSession(_host.Sessions.Begin());
            _host.Start(key, _terms.Current);
            _tray?.SetRunning(true);
            Toast(T("翻译已开始"));
            RefreshInstallButton();
        }
        catch (Exception ex)
        {
            Log.Error("启动失败：" + ex.Message);
            _homeVm.Warning = T("启动失败：") + ex.Message;
        }
        _homeVm.Refresh();
    }

    private void StopEngine()
    {
        var ended = _host.Stop(session => _feedback.LoadAll().Count(f => f.Session == session));
        _tray?.SetRunning(false);
        _homeVm.Refresh();
        UpdateBudgetTexts();
        // 停止后弹出本局总结（代替原来的“翻译已停止”提示）
        if (ended != null) OnSessionEnded(ended);
        RefreshInstallButton();
        _ = _settingsVm.CleanLogsAsync(silent: true);
    }

    private void Shutdown()
    {
        _checking?.Cancel();
        _soundCheck.Close();
        _timer.Stop();
        _updateTimer.Stop();
        _downloadCts?.Cancel();
        RebuildCorpusOnExit();
        _host.Release();
        _hotkeys?.Dispose();
        _overlay.Close();
        _wheel?.Close(); // 不关掉的话程序不会退出
        DisposeTray();
        _bridge.Paused = true;
        // “设备与接入”页改过、还没点过开始的选项也留下来
        if (_setupVm.Edited) _setupVm.Apply();
        _services.FlushSave();
    }

    private void ExtendBudget()
    {
        if (_host.Engine is not { } engine) return;
        engine.ExtendBudget(5);
        Toast(T("预算已加到 ¥{0}，继续翻译", engine.Usage.BudgetYuan.ToString("F0")));
    }

    private async void PlayClip(TimelineItem item)
    {
        try { await ClipPlayer.ToggleAsync(_cfg, item); }
        catch (Exception ex) { Toast(T("播放失败：") + ex.Message); }
    }

    // =====================================================================
    // 声音
    // =====================================================================

    private VoiceViewModel _voiceVm = null!;

    private void InitVoices()
    {
        _voiceVm = new VoiceViewModel(_services, OnVoicesApplied);
        _ = _voiceVm.Clone.CheckMineAsync();
    }

    /// <summary>音色设置改了：正在翻译的话下一句生效，控制台上的音色名也更新。</summary>
    private void OnVoicesApplied()
    {
        _host.Engine?.ApplyVoiceSettings();
        _host.Engine?.SetCatchUp(_cfg.Receive.SpeedUpWhenBehind);
        _host.Engine?.SetAskedAlert(_cfg.Receive.AlertWhenAsked);
        _homeVm.Refresh();
    }

    // =====================================================================
    // 快捷键
    // =====================================================================

    private void OnKey(string name, bool down)
    {
        if (_overlayVm.HandleRebind(name, down)) return;

        var h = _cfg.Hotkeys;
        if (RawInputHotkeys.Matches(h.OverlayEdit, name))
        {
            if (down) _overlayVm.ToggleEdit();
            return;
        }
        if (HandleWheelKey(name, down)) return; // 语音轮盘：翻译没开也能用
        var engine = _host.Engine;
        // 诊断：按住说话 / 说原声键每次按下松开都记一笔，连同当时的前台程序（排查“游戏里按键没反应”）
        if (RawInputHotkeys.Matches(h.PushToTalk, name) || RawInputHotkeys.Matches(h.HoldRawVoice, name))
            Log.Info($"快捷键 {name} {(down ? "按下" : "松开")}（前台：{RawInputHotkeys.ForegroundProcessName()}，翻译{(engine == null ? "未运行" : "运行中")}）");
        if (engine == null) return;
        if (RawInputHotkeys.Matches(h.PushToTalk, name)) engine.PushToTalk(down);
        else if (RawInputHotkeys.Matches(h.HoldOriginal, name)) engine.HoldOriginal(down);
        else if (RawInputHotkeys.Matches(h.HoldRawVoice, name)) engine.HoldRawVoice(down);
        else if (!down) return;
        else if (RawInputHotkeys.Matches(h.CancelSentence, name)) engine.CancelSentence();
        else if (RawInputHotkeys.Matches(h.ToggleSend, name)) engine.ToggleSend();
        else if (RawInputHotkeys.Matches(h.ReplayLast, name)) engine.ReplayLast();
        else if (RawInputHotkeys.Matches(h.ToggleReceive, name)) engine.ToggleReceive();
        else if (RawInputHotkeys.Matches(h.FlagLast, name)) FlagLast();
    }

    // =====================================================================
    // 状态刷新
    // =====================================================================

    private void OnLatency(LatencyRecord r)
    {
        _host.Sessions.Record(r);
        _timeline.Complete(r.Channel, r.Id, r.Outcome);
        _diagVm.Append(r.ToString());
        _homeVm.AddLatency(r);
    }

    private void RefreshStatus()
    {
        var s = _host.Engine?.GetStatus();
        UpdateCostTexts();
        _homeVm.RefreshStatus(s);
        if (s == null || !s.Running) _overlay.SetStatus(false, false, false, false, false);
        else _overlay.SetStatus(true, s.SendEnabled, s.PttDown, s.ReceiveEnabled, s.HoldOriginal);
    }

    // 演示数据：用于截图检查界面（--demo）
    private void FillDemo()
    {
        void Say(string ch, long id, string src, string tr, string? note = null)
        {
            _timeline.Apply(new SubtitleEvent(ch, id, SubtitleKind.Source, src, DateTime.Now));
            if (tr != "") _timeline.Apply(new SubtitleEvent(ch, id, SubtitleKind.Translation, tr, DateTime.Now));
            if (note != null) _timeline.Apply(new SubtitleEvent(ch, id, SubtitleKind.Info, note, DateTime.Now));
        }
        Say("发送", 1, "左边二楼有两个人，先别冲", "Two on the left, second floor. Don't push yet.");
        Say("接收", 1, "Copy that, I'm holding the stairs. One's cracked.", "收到，我守楼梯。有一个破甲了。");
        Say("接收", 2, "兄弟我在B点", "", T("对方说的是{0}，不播报", T("中文")));
        Say("发送", 2, "我们只做任务，不打人", "We're only doing contracts, not fighting.");
        _timeline.Apply(new SubtitleEvent("发送", 3, SubtitleKind.Raw, "老王你守东门，我去拿无人机", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Source, "I'm down by the stairs, can you res me?", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Translation, "我倒在楼梯那儿了，能拉我一下吗？", DateTime.Now) { AskedYou = true });
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Speaker, "B", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 3, SubtitleKind.Partial, "where is the exfil", DateTime.Now));
        // 队友长句还没说完：草稿译文，尾巴淡色
        _timeline.Apply(new SubtitleEvent("接收", 5, SubtitleKind.Partial, "They're pushing from the roof, two of them, and", DateTime.Now) { Tail = " one has a sniper" });
        _timeline.Apply(new SubtitleEvent("接收", 5, SubtitleKind.Draft, "他们从屋顶压过来了，两个人，", DateTime.Now) { Tail = "还有一个拿着狙" });
        var tone = Enumerable.Range(0, 24000).Select(i => 0.1f * MathF.Sin(i * 0.05f)).ToArray();
        _timeline.AttachAudio("发送", 2, tone, 48000);
        _timeline.AttachAudio("接收", 1, tone, 48000);
        _timeline.AttachAudio("发送", 3, tone, 48000);
        _timeline.Items.First(i => i.IsMe && i.Id == 2).IsPlaying = true;
        _timeline.Items.First(i => i.IsMate && i.Id == 2).HasFeedback = true;
        _timeline.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Speaker, "A", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 2, SubtitleKind.Speaker, "B", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 3, SubtitleKind.Speaker, "A", DateTime.Now));
        _timeline.RenameSpeaker(_timeline.Session, "A", "Ryan");
    }
}
