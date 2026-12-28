using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.App.Services;
using GVT.App.ViewModels;
using GVT.App.Views;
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
/// 页面的界面在 Views/，各页的状态和操作在 ViewModels/，翻译引擎的启停在 Services/EngineHost。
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

    public MainWindow(AppConfig cfg, TermStore terms)
    {
        InitializeComponent();
        _cfg = cfg;
        _terms = terms;
        _services = new AppServices(cfg, terms, this);
        _ledger = new UsageLedger(Path.Combine(AppConfig.ConfigDirectory, "usage.json"), cfg.Budget);
        Charge.Any += _ledger.Add;
        Closed += (_, _) => { Charge.Any -= _ledger.Add; _ledger.Dispose(); };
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

        Log.Line += line => Dispatcher.BeginInvoke(() => _diagVm.Append(line));
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        StateChanged += (_, _) =>
        {
            MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            // 最大化时 WindowChrome 会让窗口超出屏幕边缘一点
            BorderThickness = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
        _timer.Tick += (_, _) => RefreshStatus();
    }

    // =====================================================================
    // 初始化
    // =====================================================================

    /// <summary>把各页面挂上自己的 ViewModel，并接上需要主窗口配合的事。</summary>
    private void ConnectPages()
    {
        PageHome.DataContext = _homeVm;
        PageSetup.DataContext = _setupVm;
        PageOverlay.DataContext = _overlayVm;
        PageSettings.DataContext = _settingsVm;
        PageDiag.DataContext = _diagVm;
        SideLang.DataContext = _settingsVm;
        SessionView.DataContext = _sessionVm;
        _sessionVm.ReviewRequested += s => OpenReview(s.CsvPath, s.Start, s.Session);
        WhatsNewView.DataContext = _whatsNewVm;
        _settingsVm.WhatsNewRequested += _whatsNewVm.ShowLatest;

        _homeVm.PowerRequested += Power;
        _homeVm.ExtendBudgetRequested += ExtendBudget;
        _homeVm.TermsRequested += () => NavTerms.IsChecked = true;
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
        Step("界面语言", InitLanguage);
        Step("托盘和提示", InitShell);
        Step("管理员权限检查", InitElevationCheck);
        Step("文件恢复提示", ShowRecoveries);
        Step("新功能", _whatsNewVm.ShowIfUpdated);
        Step("控制台", _homeVm.Refresh);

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
            ((IShell)this).Navigate(args[pi + 1]);
        if (args.Contains("--demo")) FillDemo();
        if (args.Contains("--autostart")) _ = StartEngineAsync();
        var si = Array.IndexOf(args, "--shot");
        if (si >= 0 && si + 1 < args.Length) _ = ShootAllAsync(args[si + 1]).ContinueWith(t => { if (t.Exception != null) { File.WriteAllText(Path.Combine(args[si + 1], "error.txt"), t.Exception.ToString()); Dispatcher.Invoke(Close); } });
    }

    /// <summary>调试用：把每个页面和浮窗渲染成 PNG（只渲染本程序自己的界面，不截屏），然后退出。</summary>
    private async Task ShootAllAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        // --size 1600x900：按指定窗口大小截图（检查宽窄两种布局）
        var argv = Environment.GetCommandLineArgs();
        var szi = Array.IndexOf(argv, "--size");
        if (szi >= 0 && szi + 1 < argv.Length && argv[szi + 1].Split('x') is [var sw, var sh]) { Width = double.Parse(sw); Height = double.Parse(sh); await Task.Delay(400); }
        var pages = new (RadioButton Nav, string Name)[] { (NavHome, "home"), (NavSetup, "setup"), (NavVoice, "voice"), (NavTerms, "terms"), (NavSoundboard, "soundboard"), (NavOverlay, "overlay"), (NavSettings, "settings"), (NavDiag, "diag") };
        foreach (var (nav, name) in pages)
        {
            nav.IsChecked = true;
            await Task.Delay(900);
            SavePng(this, Path.Combine(dir, name + ".png"));
        }
        // 语音轮盘：选中右上那一格
        _wheel ??= new WheelWindow();
        _wheel.Open(GVT.Core.Soundboard.WheelSelector.Pick(_soundboardVm.Store.Clips, null), null);
        _wheel.MoveMouse(150, -150);
        await Task.Delay(400);
        SavePng(_wheel, Path.Combine(dir, "wheel.png"));
        _wheel.Dismiss();
        NavVoice.IsChecked = true;
        await Task.Delay(600);
        PageVoice.ScrollToEnd();
        await Task.Delay(300);
        SavePng(this, Path.Combine(dir, "voice-bottom.png"));
        _voiceVm.ShowReceive = true;
        await Task.Delay(400);
        SavePng(this, Path.Combine(dir, "voice-chinese.png"));
        _voiceVm.ShowReceive = false;
        await Task.Delay(300);
        PageVoice.ScrollToClone();
        foreach (var (step, file) in new[] { (CloneStep.Recording, "voice-clone-recording"), (CloneStep.Review, "voice-clone-review") })
        {
            var before = _voiceVm.Clone.Step;
            _voiceVm.Clone.ShowDemo(step);
            await Task.Delay(400);
            SavePng(this, Path.Combine(dir, file + ".png"));
            _voiceVm.Clone.Step = before;
        }
        NavTerms.IsChecked = true;
        _termsVm.OpenEditor(null, new GlossaryEntry { En = "Cardinal", KeepOriginal = true, Category = "武器", EnAliases = { "the Cardinal" } }, T("新增术语"));
        await Task.Delay(700);
        SavePng(this, Path.Combine(dir, "terms-edit.png"));
        _termsVm.EditorOpen = false;
        // 社区术语包、改进建议（演示数据，不联网）
        _termsVm.Community.ShowDemo(new[]
        {
            new PackIndexEntry { Id = "overwatch", Name = "守望先锋（Overwatch）", Game = "守望先锋", Version = "2026.12.22", Author = "游戏双译", Entries = 205, Callouts = 63, Description = "英雄国服名、大招和关键技能、地图、交大招和切后排等说法。" },
            new PackIndexEntry { Id = "rainbow6", Name = "彩虹六号：围攻", Game = "彩虹六号", Version = "2026.12.22", Author = "游戏双译", Entries = 186, Callouts = 61, Description = "干员代号和中文外号、专属装置、攻防说法、地图。" },
        });
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "terms-community.png"));
        _termsVm.Community.IsOpen = false;
        _termsVm.Suggestions.Open();
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "terms-suggestions.png"));
        _termsVm.Suggestions.IsOpen = false;
        _termsVm.Players.Open();
        _termsVm.Players.Me.Id = "NightOwl";
        _termsVm.Players.Me.Aliases = "Owl";
        _termsVm.Players.Mates[0] = new PlayerRow { Id = "Wang_Iron", ZhNames = "老王", Aliases = "Wang" };
        _termsVm.Players.Mates.Add(new PlayerRow { Id = "Bluebird77", ZhNames = "蓝鸟" });
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "terms-players.png"));
        _termsVm.Players.IsOpen = false;
        NavHome.IsChecked = true;
        ShowUpdateBanner(new GVT.Core.Maintenance.ReleaseInfo(new Version(1, 0, 4), "v1.0.4", "1.0.4",
            "## 新功能\n- **术语包**：按游戏切换\n- 对话记录里可以直接纠错", "", "GameVoiceTranslator-Setup-1.0.4.exe", "", 0, ""));
        UpdateNotesBox.Visibility = Visibility.Visible;
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "update.png"));
        UpdateBanner.Visibility = Visibility.Collapsed;
        if (_timeline.Items.FirstOrDefault(i => i.IsMate && i.Id == 1) is { } fbItem)
        {
            OpenFeedback(fbItem);
            ((CheckBox)FbTypes.Children[1]).IsChecked = true;
            FbTermToggle.IsChecked = true;
            FbTermPanel.Visibility = Visibility.Visible;
            FbTermWord.Text = "cracked";
            await Task.Delay(500);
            SavePng(this, Path.Combine(dir, "feedback.png"));
            FeedbackDialog.Visibility = Visibility.Collapsed;
        }
        await ShootSessionSummaryAsync(dir);
        _whatsNewVm.ShowLatest();
        await Task.Delay(400);
        SavePng(this, Path.Combine(dir, "whatsnew.png"));
        _whatsNewVm.IsOpen = false;
        ShowReviewDemo();
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "review.png"));
        _review.CloseCommand.Execute(null);
        _review.OpenSample();
        await Task.Delay(400);
        SavePng(this, Path.Combine(dir, "review-sample.png"));
        _review.CloseCommand.Execute(null);
        await Task.Delay(300);
        if (args_EditOverlay()) { _overlay.SetEditMode(true); await Task.Delay(400); }
        SavePng(_overlay, Path.Combine(dir, "float.png"));
        if (_overlay.Toolbar is { IsVisible: true } tb) SavePng(tb, Path.Combine(dir, "toolbar.png"));
        await ShootShellAsync(dir);
        // 历史记录：选局对话框、打开后的对话
        NavHome.IsChecked = true;
        OpenHistory();
        await Task.Delay(600);
        SavePng(this, Path.Combine(dir, "history.png"));
        if (HistoryList.Children.Count > 0)
        {
            var rows = HistoryList.Children.OfType<DockPanel>().Select(p => p.Children.OfType<Button>().Last());
            HistorySession_Click(rows.MaxBy(b => ((HistorySession)b.Tag).Total)!, new RoutedEventArgs());
            await Task.Delay(3000); // 八百多句要排版两秒左右
            SavePng(this, Path.Combine(dir, "history-loaded.png"));
        }
        // 运行中切换界面语言：已经打开的页面和对话卡片要跟着变
        NavHome.IsChecked = true;
        HistoryDialog.Visibility = Visibility.Collapsed; // 没有历史时选局对话框还开着
        var from = Loc.Instance.Language;
        foreach (var (code, _) in Loc.Languages.Where(l => l.Code != from))
        {
            _settingsVm.SetLanguageCommand.Execute(code);
            foreach (var (nav, name) in pages)
            {
                nav.IsChecked = true;
                await Task.Delay(700);
                SavePng(this, Path.Combine(dir, $"switched-{name}-{code}.png"));
            }
        }
        Close();
    }

    private static bool args_EditOverlay() => Environment.GetCommandLineArgs().Contains("--edit");

    // 只取元素自身的布局区域：收起的控件会带着旧位置，按内容范围取会把整张图缩小
    private static VisualBrush LayoutBrush(FrameworkElement el) => new(el) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, el.ActualWidth, el.ActualHeight) };

    private static void SavePng(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w == Application.Current.MainWindow ? (Brush)Application.Current.FindResource("B.Bg") : new SolidColorBrush(Color.FromRgb(0x3A, 0x44, 0x38)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(LayoutBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    // =====================================================================
    // 窗口与导航
    // =====================================================================

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHost == null) return;
        var (page, title) = sender == NavSetup ? ((FrameworkElement)PageSetup, T("设备与接入"))
            : sender == NavVoice ? (PageVoice, T("声音"))
            : sender == NavTerms ? (PageTerms, T("术语"))
            : sender == NavSoundboard ? (PageSoundboard, T("语音包"))
            : sender == NavOverlay ? (PageOverlay, T("浮窗与快捷键"))
            : sender == NavSettings ? (PageSettings, T("设置"))
            : sender == NavDiag ? (PageDiag, T("诊断与日志"))
            : (PageHome, T("控制台"));
        foreach (FrameworkElement p in PageHost.Children) p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = title;
        if (page == PageTerms) RefreshTermsPage();
        var slide = new TranslateTransform(0, 10);
        page.RenderTransform = slide;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    public void Toast(string text)
    {
        ToastText.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2200))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2500))));
        ToastBox.BeginAnimation(OpacityProperty, fade);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>左下角的运行状态灯跟着控制台走。</summary>
    private void UpdateSideStatus()
    {
        SideDot.Tag = _homeVm.Running;
        SideDot.Fill = (Brush)FindResource(_homeVm.Running ? "B.Ok" : "B.Text3");
        SideStatus.Text = _homeVm.SideStatus;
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
        SoundCheckView.Close(); // 试音占着设备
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
        SoundCheckView.Close();
        _timer.Stop();
        _updateTimer.Stop();
        _downloadCts?.Cancel();
        RebuildCorpusOnExit();
        _host.Release();
        _hotkeys?.Dispose();
        _overlay.Close();
        _wheel?.Close(); // 不关掉的话程序不会退出
        DisposeTray();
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
        PageVoice.DataContext = _voiceVm;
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
