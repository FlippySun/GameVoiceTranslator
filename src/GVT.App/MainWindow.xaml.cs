using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.App.ViewModels;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;
using GVT.Core.Pipeline;

namespace GVT.App;

public sealed class HotkeyRow : Observable
{
    private string _display = "";
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string Display { get => _display; set => Set(ref _display, value); }
}

public partial class MainWindow : Window, GVT.App.Services.IShell
{
    private static string DefaultItem => T("（系统默认设备）");
    private static string NotFoundSuffix => T("（未找到）");
    private readonly AppConfig _cfg;
    private readonly TermStore _terms;
    private readonly GVT.App.Services.AppServices _services;
    private readonly OverlayWindow _overlay;
    private readonly TimelineStore _timeline = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<HotkeyRow> _hotkeyRows = new();
    private readonly List<string> _logLines = new();
    private readonly List<double> _sendLat = new(), _recvLat = new();
    private RawInputHotkeys? _hotkeys;
    private Engine? _engine;
    /// <summary>每天的花费累计（翻译、检查、试听、重听都算）。</summary>
    private readonly UsageLedger _ledger;
    private Process? _watchdog;
    private EventWaitHandle? _watchdogGraceful;
    private HotkeyRow? _rebinding;
    private bool _loading = true;
    private bool _scrollPending;

    public MainWindow(AppConfig cfg, TermStore terms)
    {
        InitializeComponent();
        _cfg = cfg;
        _terms = terms;
        _services = new GVT.App.Services.AppServices(cfg, terms, this);
        _ledger = new UsageLedger(System.IO.Path.Combine(AppConfig.ConfigDirectory, "usage.json"), cfg.Budget);
        GVT.Core.Aliyun.Charge.Any += _ledger.Add;
        Closed += (_, _) => { GVT.Core.Aliyun.Charge.Any -= _ledger.Add; _ledger.Dispose(); };
        // 浮窗条目不再按条数截断：浮窗多高就显示多少，放不下的旧条目从顶上滚出去。这里只是防止无限增长
        _timeline.RecentMax = 40;
        _overlay = new OverlayWindow(cfg, _timeline);
        _overlay.StyleChanged += () => Dispatcher.BeginInvoke(SyncOverlayStyle);
        _overlay.EditModeChanged += editing => Dispatcher.BeginInvoke(() =>
        {
            OverlayEditBtn.Content = editing ? T("完成并锁定") : T("调整位置和大小");
            if (!editing) { _cfg.Save(); Toast(T("浮窗位置和大小已保存")); }
        });

        TimelineList.ItemsSource = _timeline.Items;
        _timeline.Items.CollectionChanged += (_, _) =>
        {
            TimelineEmpty.Visibility = _timeline.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // 一次加很多句（打开历史记录）时只滚一次
            if (_scrollPending) return;
            _scrollPending = true;
            Dispatcher.BeginInvoke(() => { _scrollPending = false; TimelineScroll?.ScrollToEnd(); }, DispatcherPriority.Background);
        };

        Log.Line += line => Dispatcher.BeginInvoke(() => AddLog(line));
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        StateChanged += (_, _) =>
        {
            MaxBtn.Content = WindowState == WindowState.Maximized ? "" : "";
            // 最大化时 WindowChrome 会让窗口超出屏幕边缘一点
            BorderThickness = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
        _timer.Tick += (_, _) => RefreshStatus();
    }

    // =====================================================================
    // 初始化
    // =====================================================================

    /// <summary>启动时的一步：出错只记日志（带上是哪一步），后面的照常进行。</summary>
    private static void Step(string name, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"启动时“{name}”出错，已跳过：{ex}"); }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateKeyStatus();
        LoadDevices();
        ShowGuide("MW4");
        (_cfg.Send.Gate == GateMode.PushToTalk ? GatePtt : GateVad).IsChecked = true;
        (_cfg.DashScope.LlmModel switch { TranslationStyles.Fast => TrFast, TranslationStyles.Balanced => TrBalanced, _ => TrNatural }).IsChecked = true;
        (IsQwen3Asr(_cfg.Receive.AsrModel) ? RecvAsrQwen3 : RecvAsrFun).IsChecked = true;
        (IsQwen3Asr(_cfg.Send.AsrModel) ? SendAsrQwen3 : SendAsrFun).IsChecked = true;
        SaveAudioCheck.IsChecked = _cfg.Debug.SaveUtteranceAudio;
        StreamCheck.IsChecked = _cfg.Send.StreamWhileHolding;
        StreamOption_Changed(this, new RoutedEventArgs());
        DoubleTapCheck.IsChecked = _cfg.Send.DoubleTapCancel;
        DoubleTapCheck.Checked += (_, _) => DoubleTapChanged();
        DoubleTapCheck.Unchecked += (_, _) => DoubleTapChanged();
        SelectHold(_cfg.Send.HoldBeforeSendMs);
        (_cfg.Receive.ListenMode == ReceiveListenMode.Both ? ListenBoth : ListenFirst).IsChecked = true;
        CatchUpCheck.IsChecked = _cfg.Receive.SpeedUpWhenBehind;
        AskedCheck.IsChecked = _cfg.Receive.AlertWhenAsked;
        // 每一步单独兜底：某一步出错（例如 1.0.4 的托盘图标）只记日志，不能连带跳过后面的快捷键、状态刷新
        Step("声音", InitVoices);
        Step("浮窗", LoadOverlaySettings);
        Step("快捷键列表", LoadHotkeys);
        Step("术语", InitTerms);
        Step("术语包名称", UpdatePackLabel);
        Step("更新检查", InitMaintenance);
        Step("反馈", InitFeedback);
        Step("赛后复盘", InitReview);
        Step("语音包", InitSoundboard);
        Step("界面语言", InitLanguage);
        Step("托盘和提示", InitShell);
        Step("管理员权限检查", InitElevationCheck);
        Step("文件恢复提示", ShowRecoveries);
        Step("控制台", UpdateHero);
        _loading = false;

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
            (args[pi + 1] switch { "setup" => NavSetup, "voice" => NavVoice, "terms" => NavTerms, "overlay" => NavOverlay, "soundboard" => NavSoundboard, "settings" => NavSettings, "diag" => NavDiag, _ => NavHome }).IsChecked = true;
        if (args.Contains("--demo")) FillDemo();
        if (args.Contains("--autostart")) _ = StartEngineAsync();
        var si = Array.IndexOf(args, "--shot");
        if (si >= 0 && si + 1 < args.Length) _ = ShootAllAsync(args[si + 1]).ContinueWith(t => { if (t.Exception != null) { File.WriteAllText(System.IO.Path.Combine(args[si + 1], "error.txt"), t.Exception.ToString()); Dispatcher.Invoke(Close); } });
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
            SavePng(this, System.IO.Path.Combine(dir, name + ".png"));
        }
        // 语音轮盘：选中右上那一格
        _wheel ??= new WheelWindow();
        _wheel.Open(GVT.Core.Soundboard.WheelSelector.Pick(_soundboardVm.Store.Clips, null), null);
        _wheel.MoveMouse(150, -150);
        await Task.Delay(400);
        SavePng(_wheel, System.IO.Path.Combine(dir, "wheel.png"));
        _wheel.Dismiss();
        NavVoice.IsChecked = true;
        await Task.Delay(600);
        PageVoice.ScrollToEnd();
        await Task.Delay(300);
        SavePng(this, System.IO.Path.Combine(dir, "voice-bottom.png"));
        NavTerms.IsChecked = true;
        _termsVm.OpenEditor(null, new GlossaryEntry { En = "Cardinal", KeepOriginal = true, Category = "武器", EnAliases = { "the Cardinal" } }, T("新增术语"));
        await Task.Delay(700);
        SavePng(this, System.IO.Path.Combine(dir, "terms-edit.png"));
        _termsVm.EditorOpen = false;
        // 社区术语包、改进建议（演示数据，不联网）
        _termsVm.Community.ShowDemo(new[]
        {
            new GVT.Core.Config.PackIndexEntry { Id = "overwatch", Name = "守望先锋（Overwatch）", Game = "守望先锋", Version = "2026.12.22", Author = "游戏双译", Entries = 205, Callouts = 63, Description = "英雄国服名、大招和关键技能、地图、交大招和切后排等说法。" },
            new GVT.Core.Config.PackIndexEntry { Id = "rainbow6", Name = "彩虹六号：围攻", Game = "彩虹六号", Version = "2026.12.22", Author = "游戏双译", Entries = 186, Callouts = 61, Description = "干员代号和中文外号、专属装置、攻防说法、地图。" },
        });
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "terms-community.png"));
        _termsVm.Community.IsOpen = false;
        _termsVm.Suggestions.Open();
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "terms-suggestions.png"));
        _termsVm.Suggestions.IsOpen = false;
        _termsVm.Players.Open();
        _termsVm.Players.Me.Id = "NightOwl";
        _termsVm.Players.Me.Aliases = "Owl";
        _termsVm.Players.Mates[0] = new ViewModels.PlayerRow { Id = "Wang_Iron", ZhNames = "老王", Aliases = "Wang" };
        _termsVm.Players.Mates.Add(new ViewModels.PlayerRow { Id = "Bluebird77", ZhNames = "蓝鸟" });
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "terms-players.png"));
        _termsVm.Players.IsOpen = false;
        NavHome.IsChecked = true;
        ShowUpdateBanner(new GVT.Core.Maintenance.ReleaseInfo(new Version(1, 0, 4), "v1.0.4", "1.0.4",
            "## 新功能\n- **术语包**：按游戏切换\n- 对话记录里可以直接纠错", "", "GameVoiceTranslator-Setup-1.0.4.exe", "", 0, ""));
        UpdateNotesBox.Visibility = Visibility.Visible;
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "update.png"));
        UpdateBanner.Visibility = Visibility.Collapsed;
        if (_timeline.Items.FirstOrDefault(i => i.IsMate && i.Id == 1) is { } fbItem)
        {
            Feedback_Click(new Button { Tag = fbItem }, new RoutedEventArgs());
            ((CheckBox)FbTypes.Children[1]).IsChecked = true;
            FbTermToggle.IsChecked = true;
            FbTermPanel.Visibility = Visibility.Visible;
            FbTermWord.Text = "cracked";
            await Task.Delay(500);
            SavePng(this, System.IO.Path.Combine(dir, "feedback.png"));
            FeedbackDialog.Visibility = Visibility.Collapsed;
        }
        var demoReport = new SessionReport(DateTime.Now.AddMinutes(-83));
        foreach (var (ch, outcome, ms) in new[] { ("接收", "done", 1100.0), ("接收", "done", 1200.0), ("接收", "backchannel", 0), ("接收", "already-target", 0), ("发送", "done", 1000.0) })
            demoReport.Add(new LatencyRecord { Channel = ch, Outcome = outcome, EndToPlayMs = outcome == "done" ? ms : null });
        ShowReport(demoReport.Build(DateTime.Now, 1.84, 3));
        await Task.Delay(500);
        SavePng(this, System.IO.Path.Combine(dir, "report.png"));
        ReportBox.Visibility = Visibility.Collapsed;
        ShowReviewDemo();
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "review.png"));
        _review.CloseCommand.Execute(null);
        _review.OpenSample();
        await Task.Delay(400);
        SavePng(this, System.IO.Path.Combine(dir, "review-sample.png"));
        _review.CloseCommand.Execute(null);
        await Task.Delay(300);
        if (args_EditOverlay()) { _overlay.SetEditMode(true); await Task.Delay(400); }
        SavePng(_overlay, System.IO.Path.Combine(dir, "float.png"));
        if (_overlay.Toolbar is { IsVisible: true } tb) SavePng(tb, System.IO.Path.Combine(dir, "toolbar.png"));
        await ShootShellAsync(dir);
        // 历史记录：选局对话框、打开后的对话
        NavHome.IsChecked = true;
        History_Click(this, new RoutedEventArgs());
        await Task.Delay(600);
        SavePng(this, System.IO.Path.Combine(dir, "history.png"));
        if (HistoryList.Children.Count > 0)
        {
            var rows = HistoryList.Children.OfType<DockPanel>().Select(p => p.Children.OfType<Button>().Last());
            HistorySession_Click(rows.MaxBy(b => ((HistorySession)b.Tag).Total)!, new RoutedEventArgs());
            await Task.Delay(3000); // 八百多句要排版两秒左右
            SavePng(this, System.IO.Path.Combine(dir, "history-loaded.png"));
        }
        // 运行中切换界面语言：已经打开的页面和对话卡片要跟着变
        NavHome.IsChecked = true;
        HistoryDialog.Visibility = Visibility.Collapsed; // 没有历史时选局对话框还开着
        Language_Click(Loc.Instance.IsChinese ? SideLangEn : SideLangZh, new RoutedEventArgs());
        await Task.Delay(800);
        SavePng(this, System.IO.Path.Combine(dir, "switched-home.png"));
        NavSettings.IsChecked = true;
        await Task.Delay(700);
        SavePng(this, System.IO.Path.Combine(dir, "switched-settings.png"));
        Close();
    }

    private static bool args_EditOverlay() => Environment.GetCommandLineArgs().Contains("--edit");

    private static void SavePng(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w == Application.Current.MainWindow ? (Brush)Application.Current.FindResource("B.Bg") : new SolidColorBrush(Color.FromRgb(0x3A, 0x44, 0x38)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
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
        if (page == PageDiag) { LogList.ItemsSource = null; LogList.ItemsSource = _logLines; LogScroll.ScrollToEnd(); }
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

    // =====================================================================
    // 设备与接入
    // =====================================================================

    private void LoadDevices()
    {
        try
        {
            var capture = DeviceCatalog.ListCapture();
            var render = DeviceCatalog.ListRender();
            Fill(MicCombo, capture, _cfg.Send.MicDevice);
            Fill(SendOutCombo, render, _cfg.Send.OutputDevice);
            Fill(SourceCombo, capture, _cfg.Receive.SourceDevice);
            Fill(HeadphoneCombo, render, _cfg.Receive.HeadphoneDevice);
            var drivers = GVT.Core.Setup.EnvironmentCheck.Drivers(render, capture);
            SetChip(CableAChip, CableAText, drivers.SendCable, T("VB-CABLE（发送）已安装"), T("未检测到 VB-CABLE"));
            SetChip(CableBChip, CableBText, drivers.RecvCable, T("Hi-Fi Cable（接收）已安装"), T("未检测到 Hi-Fi Cable"));
            UpdateEnvStatus(drivers);
        }
        catch (Exception ex)
        {
            Log.Error("读取设备失败：" + ex.Message);
        }
    }

    private void SetChip(Border chip, TextBlock text, bool ok, string okText, string badText)
    {
        chip.Background = (Brush)FindResource(ok ? "B.OkSoft" : "B.DangerSoft");
        text.Foreground = (Brush)FindResource(ok ? "B.Ok" : "B.Danger");
        text.Text = (ok ? "✓  " : "!  ") + (ok ? okText : badText);
    }

    private static void Fill(ComboBox box, IReadOnlyList<string> names, string configured)
    {
        var items = new List<string> { DefaultItem };
        items.AddRange(names);
        if (!string.IsNullOrWhiteSpace(configured) && !names.Any(n => n.Contains(configured, StringComparison.OrdinalIgnoreCase)))
            items.Add(configured + NotFoundSuffix);
        box.ItemsSource = items;
        box.SelectedItem = string.IsNullOrWhiteSpace(configured) ? DefaultItem
            : items.FirstOrDefault(n => n.Contains(configured, StringComparison.OrdinalIgnoreCase)) ?? DefaultItem;
    }

    private static string Picked(ComboBox box)
    {
        var s = box.SelectedItem as string ?? "";
        if (s == DefaultItem) return "";
        return s.EndsWith(NotFoundSuffix) ? s[..^NotFoundSuffix.Length] : s;
    }

    private void ExtendBudget_Click(object sender, RoutedEventArgs e)
    {
        if (_engine == null) return;
        _engine.ExtendBudget(5);
        Toast(T("预算已加到 ¥{0}，继续翻译", _engine.Usage.BudgetYuan.ToString("F0")));
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e) { _loading = true; LoadDevices(); _loading = false; RecheckNotice(); Toast(T("设备列表已刷新")); }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ApiKeyBox.Password)) return;
        SecretStore.SaveApiKey(ApiKeyBox.Password);
        ApiKeyBox.Clear();
        UpdateKeyStatus();
        Toast(T("API Key 已加密保存，正在检查能不能用…"));
        _ = CheckNewKeyAsync();
    }

    /// <summary>刚保存的 Key 马上试一下，不用等到开始翻译才发现填错了。</summary>
    private async Task CheckNewKeyAsync()
    {
        if (_engine != null || _checking != null || SecretStore.GetApiKey() is not { } key) return;
        ApplyFormToConfig();
        if (await CheckServiceAsync(key, starting: false)) Toast(T("API Key 可以用"));
    }

    private void UpdateKeyStatus(bool? forceHas = null)
    {
        bool has = forceHas ?? SecretStore.HasApiKey;
        KeyChip.Background = (Brush)FindResource(has ? "B.OkSoft" : "B.DangerSoft");
        KeyChipText.Foreground = (Brush)FindResource(has ? "B.Ok" : "B.Danger");
        KeyChipText.Text = has ? T("✓  已保存") : T("未设置");
        // 没配置时，把状态标签换成直达阿里云百炼创建 Key 页面的按钮
        KeyChip.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        CreateKeyBtn.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        RecheckNotice();
    }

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

    private void Guide_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string key } && GuideList != null) { _guideKey = key; ShowGuide(key); }
    }

    private void ShowGuide(string key) => GuideList.ItemsSource = Guides[key].Select(t => Tuple.Create(T(t.Item1), T(t.Item2))).ToList();

    private static bool IsQwen3Asr(string? model) => model?.StartsWith("qwen3-asr", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>边说边翻只在“按住说话 + Fun-ASR”时可用，其他组合下灰掉并说明原因。</summary>
    private void StreamOption_Changed(object sender, RoutedEventArgs e)
    {
        if (StreamCheck == null || GateVad == null || SendAsrQwen3 == null) return;
        bool vad = GateVad.IsChecked == true, qwen = SendAsrQwen3.IsChecked == true;
        StreamCheck.IsEnabled = !vad && !qwen;
        StreamCheck.Opacity = StreamCheck.IsEnabled ? 1 : 0.5;
        StreamCheckText.Text = vad ? T("边说边翻（语音激活本来就按停顿断句，不需要）")
            : qwen ? T("边说边翻（需要“识别我的中文”选 Fun-ASR）")
            : T("边说边翻：说完一个分句就先发给队友");
    }

    private void ApplyFormToConfig()
    {
        _cfg.Send.MicDevice = Picked(MicCombo);
        _cfg.Send.OutputDevice = Picked(SendOutCombo);
        _cfg.Receive.SourceDevice = Picked(SourceCombo);
        _cfg.Receive.HeadphoneDevice = Picked(HeadphoneCombo);
        _cfg.Send.Gate = GateVad.IsChecked == true ? GateMode.VoiceActivity : GateMode.PushToTalk;
        _cfg.DashScope.Translator = TranslatorKind.Llm;
        _cfg.DashScope.LlmModel = TrFast.IsChecked == true ? TranslationStyles.Fast
            : TrBalanced.IsChecked == true ? TranslationStyles.Balanced
            : TranslationStyles.Natural;
        _cfg.Receive.AsrModel = RecvAsrFun.IsChecked == true ? "fun-asr-realtime" : "qwen3-asr-flash-realtime";
        _cfg.Send.AsrModel = SendAsrQwen3.IsChecked == true ? "qwen3-asr-flash-realtime" : "fun-asr-realtime";
        _cfg.Send.StreamWhileHolding = StreamCheck.IsChecked == true;
        _cfg.Send.DoubleTapCancel = DoubleTapCheck.IsChecked == true;
        _cfg.Send.HoldBeforeSendMs = PickedHold();
        _cfg.Receive.SpeakerId = SpeakerIdCheck.IsChecked == true;
        _cfg.Save();
    }

    /// <summary>“发出前等一下”选中离设置值最近的一档。</summary>
    private void SelectHold(int ms)
    {
        var options = HoldSegments.Children.OfType<RadioButton>().ToList();
        options.OrderBy(r => Math.Abs(int.Parse((string)r.Tag) - ms)).First().IsChecked = true;
    }

    private int PickedHold()
        => HoldSegments.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) is { Tag: string t } ? int.Parse(t) : _cfg.Send.HoldBeforeSendMs;

    /// <summary>双击取消开关立即生效（引擎每次松键时读配置），同时更新快捷键说明和卡片上的取消提示。</summary>
    private void DoubleTapChanged()
    {
        _cfg.Send.DoubleTapCancel = DoubleTapCheck.IsChecked == true;
        _cfg.Save();
        UpdateCancelHint();
        LoadHotkeys();
    }

    /// <summary>“即将发出”的卡片上提示怎么取消。</summary>
    private void UpdateCancelHint()
    {
        var h = _cfg.Hotkeys;
        TimelineItem.CancelHint = _cfg.Send.DoubleTapCancel && _cfg.Send.Gate == GateMode.PushToTalk && !string.IsNullOrEmpty(h.PushToTalk)
            ? T("双击{0}取消", KeyName(h.PushToTalk))
            : !string.IsNullOrEmpty(h.CancelSentence) ? T("按 {0} 取消", KeyName(h.CancelSentence)) : "";
    }

    // =====================================================================
    // 启停
    // =====================================================================

    private void Power_Click(object sender, RoutedEventArgs e)
    {
        if (_engine != null) StopEngine();
        else if (_checking != null) _checking.Cancel();
        else _ = StartEngineAsync();
    }

    private async Task StartEngineAsync(bool skipCheck = false)
    {
        if (_engine != null || _checking != null) return;
        SoundCheckView.Close(); // 试音占着设备
        ApplyFormToConfig();
        // 开始前检查 API Key、虚拟声卡、设备选择，缺什么一次列出来
        if (!Preflight()) return;
        var key = SecretStore.GetApiKey()!;
        // 再真的试一遍 Key、余额、网络和选中的模型（约一秒）
        if (!skipCheck && !await CheckServiceAsync(key, starting: true)) return;
        if (_engine != null) return;
        WarnText.Text = "";
        try
        {
            BeginSessionReport();
            var glossary = _terms.Current;
            var services = new DashScopeServices(_cfg.DashScope, key, glossary);
            _engine = new Engine(_cfg, services, glossary, AppContext.BaseDirectory);
            _engine.Subtitle += ev => Dispatcher.BeginInvoke(() => _timeline.Apply(ev));
            _engine.Latency += r => Dispatcher.BeginInvoke(() => OnLatency(r));
            var rate = _engine.TtsSampleRate;
            _engine.UtteranceAudio += (ch, id, audio) => Dispatcher.BeginInvoke(() => _timeline.AttachAudio(ch, id, audio, rate));
            _engine.Start();
            StartWatchdog();
            _tray?.SetRunning(true);
            Toast(T("翻译已开始"));
            RefreshInstallButton();
        }
        catch (Exception ex)
        {
            _engine?.Dispose();
            _engine = null;
            Log.Error("启动失败：" + ex.Message);
            WarnText.Text = T("启动失败：") + ex.Message;
        }
        UpdateHero();
    }

    private void StopEngine()
    {
        if (_engine != null) EndSessionReport(_engine);
        _engine?.Dispose();
        _engine = null;
        StopWatchdog();
        _tray?.SetRunning(false);
        UpdateHero();
        UpdateBudgetTexts();
        // 停止后弹出本局报告（代替原来的“翻译已停止”提示）
        RefreshInstallButton();
        _ = CleanLogsAsync(silent: true);
    }

    private void Shutdown()
    {
        _checking?.Cancel();
        SoundCheckView.Close();
        _timer.Stop();
        _updateTimer.Stop();
        _downloadCts?.Cancel();
        RebuildCorpusOnExit();
        _engine?.Dispose();
        _engine = null;
        StopWatchdog();
        _hotkeys?.Dispose();
        _overlay.Close();
        _wheel?.Close(); // 不关掉的话程序不会退出
        DisposeTray();
        _cfg.Save();
    }

    private void UpdateHero()
    {
        bool running = _engine?.Running == true;
        UpdateCancelHint();
        PowerBtn.Tag = running;
        HeroTitle.Text = running ? T("翻译进行中") : T("准备就绪");
        var send = VoiceCatalog.Find(_cfg.Send.Voice)?.DisplayName ?? _cfg.Send.Voice;
        var recv = VoiceCatalog.Find(_cfg.Receive.Voice)?.DisplayName ?? _cfg.Receive.Voice;
        SendSub.Text = T("中文 → 英文 · {0}", send);
        RecvSub.Text = T("英文 → 中文 · {0}", recv);
        SendHint.Text = (_cfg.Send.Gate == GateMode.PushToTalk ? T("按住 {0} 说话", KeyName(_cfg.Hotkeys.PushToTalk)) : T("语音激活：直接说话"))
            + (string.IsNullOrEmpty(_cfg.Hotkeys.HoldRawVoice) ? "" : " · " + T("按住 {0} 说原声", KeyName(_cfg.Hotkeys.HoldRawVoice)));
        RecvHint.Text = T("按住 {0} 临时听原声", KeyName(_cfg.Hotkeys.HoldOriginal));
        ListenTip.ToolTip = T("压低，听译音：队友原声一直压得较低，以中文译音为主。\n原声 + 译音：原声保持正常音量，播译音时稍微压低。\n")
            + T("任何时候按住 {0} 都可以只听原声。", KeyName(_cfg.Hotkeys.HoldOriginal));
        SideDot.Tag = running;
        SideDot.Fill = (Brush)FindResource(running ? "B.Ok" : "B.Text3");
        SideStatus.Text = running ? T("翻译运行中") : T("未运行");
        WarnBox.Visibility = string.IsNullOrEmpty(WarnText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ExtendBudgetBtn.Visibility = _engine?.BudgetPaused == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // =====================================================================
    // 控制台开关
    // =====================================================================

    private void SendToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_engine?.Send != null) { if (_engine.SendOn != SendToggle.IsChecked) _engine.ToggleSend(); }
        else _cfg.Send.Enabled = SendToggle.IsChecked == true;
    }

    private void ReceiveToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_engine?.Receive != null) { if (_engine.ReceiveOn != ReceiveToggle.IsChecked) _engine.ToggleReceive(); }
        else _cfg.Receive.Enabled = ReceiveToggle.IsChecked == true;
    }

    private void Listen_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var mode = ListenBoth.IsChecked == true ? ReceiveListenMode.Both : ReceiveListenMode.TranslationFirst;
        _cfg.Receive.ListenMode = mode;
        _engine?.SetListenMode(mode);
        _cfg.Save();
    }

    private void CatchUp_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Receive.SpeedUpWhenBehind = CatchUpCheck.IsChecked == true;
        _engine?.SetCatchUp(_cfg.Receive.SpeedUpWhenBehind);
        _cfg.Save();
    }

    private void Asked_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Receive.AlertWhenAsked = AskedCheck.IsChecked == true;
        _engine?.SetAskedAlert(_cfg.Receive.AlertWhenAsked);
        _cfg.Save();
    }

    private async void PlayClip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TimelineItem item }) return;
        try { await ClipPlayer.ToggleAsync(_cfg, item); }
        catch (Exception ex) { Toast(T("播放失败：") + ex.Message); }
    }

    private void ClearTimeline_Click(object sender, RoutedEventArgs e) { ClipPlayer.Stop(); _timeline.Clear(); }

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
        _engine?.ApplyVoiceSettings();
        UpdateHero();
    }

    // =====================================================================
    // 浮窗
    // =====================================================================

    private void LoadOverlaySettings()
    {
        var o = _cfg.Overlay;
        OverlayVisible.IsChecked = o.Visible;
        OvFont.Value = o.FontSize;
        OvOpacity.Value = o.Opacity;
        OvHold.Value = o.HoldSeconds <= 0 ? OvHold.Maximum : Math.Min(o.HoldSeconds, OvHold.Maximum - 5);
        OvShowOriginal.IsChecked = o.ShowOriginal;
        OverlayEditHint.Text = T("按 {0} 进入编辑，再按一次锁定", KeyName(_cfg.Hotkeys.OverlayEdit));
        UpdateOverlayTexts();
    }

    private void UpdateOverlayTexts()
    {
        if (OvFontText == null || OvOpacityText == null || OvHoldText == null) return;
        OvFontText.Text = $"{OvFont.Value:F0}";
        OvOpacityText.Text = $"{OvOpacity.Value * 100:F0}%";
        OvHoldText.Text = OvHold.Value >= OvHold.Maximum ? T("一直保留") : T("{0} 秒", OvHold.Value.ToString("F0"));
    }

    private void Overlay_Changed(object sender, RoutedEventArgs e)
    {
        UpdateOverlayTexts();
        if (_loading) return;
        var o = _cfg.Overlay;
        o.FontSize = Math.Round(OvFont.Value);
        o.Opacity = Math.Round(OvOpacity.Value, 2);
        o.HoldSeconds = OvHold.Value >= OvHold.Maximum ? 0 : OvHold.Value;
        o.ShowOriginal = OvShowOriginal.IsChecked == true;
        _overlay.ApplyStyle();
        _cfg.Save();
    }

    private void OverlayVisible_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Overlay.Visible = OverlayVisible.IsChecked == true;
        if (_cfg.Overlay.Visible) _overlay.Show(); else _overlay.Hide();
        _cfg.Save();
    }

    private void OverlayEdit_Click(object sender, RoutedEventArgs e)
    {
        if (!_overlay.IsVisible) { _overlay.Show(); OverlayVisible.IsChecked = _cfg.Overlay.Visible = true; }
        _overlay.ToggleEditMode();
    }

    /// <summary>浮窗编辑工具栏 / 滚轮改了样式，同步到设置页并保存。</summary>
    public void SyncOverlayStyle()
    {
        _loading = true;
        OvFont.Value = _cfg.Overlay.FontSize;
        OvOpacity.Value = _cfg.Overlay.Opacity;
        OvShowOriginal.IsChecked = _cfg.Overlay.ShowOriginal;
        _cfg.Save();
        UpdateOverlayTexts();
        _loading = false;
    }

    // =====================================================================
    // 快捷键
    // =====================================================================

    private void LoadHotkeys()
    {
        _hotkeyRows.Clear();
        void Row(string key, string title, string desc) => _hotkeyRows.Add(new HotkeyRow { Key = key, Title = title, Description = desc });
        Row(nameof(HotkeyConfig.PushToTalk), T("按住说话"), _cfg.Send.DoubleTapCancel
            ? T("按住时录音，松开后这句会完整翻译并发出；松开后快速双击取消刚说的那句")
            : T("按住时录音，松开后这句会完整翻译并发出"));
        Row(nameof(HotkeyConfig.CancelSentence), T("取消本句"), T("丢弃正在录的和还没发出的英文（已播出的无法撤回）"));
        Row(nameof(HotkeyConfig.ToggleSend), T("停止 / 恢复发送"), T("立即静音虚拟麦克风，清空待发内容"));
        Row(nameof(HotkeyConfig.HoldRawVoice), T("按住说原声（不翻译）"), T("按住时麦克风原声直接发给队友，不识别、不翻译；还没播完的英文译音先暂停，松开后接着播"));
        Row(nameof(HotkeyConfig.HoldOriginal), T("按住听原声"), T("暂停中文播报，队友原声恢复正常音量"));
        Row(nameof(HotkeyConfig.ReplayLast), T("重播上一句中文"), T("只在自己耳机里重播，不会发给队友"));
        Row(nameof(HotkeyConfig.ToggleReceive), T("停止 / 恢复中文播报"), T("队友原声照常能听到"));
        Row(nameof(HotkeyConfig.FlagLast), T("刚才那句不对"), T("记下刚出结果的那一句和它的录音，耳机里响一声；停止翻译后在复盘里处理"));
        Row(nameof(HotkeyConfig.SoundWheel), T("语音包轮盘"), T("按住弹出轮盘，滑动鼠标选一段、松手发给队友；停在中间松手是取消（正在放时是停止）。游戏视角会跟着动一点"));
        Row(nameof(HotkeyConfig.OverlayEdit),T("编辑浮窗"), T("进入后可拖动、调整大小，并调背景透明度、字号、文字颜色；再按一次锁定"));
        foreach (var r in _hotkeyRows) r.Display = KeyName(GetHotkey(r.Key));
        HotkeyList.ItemsSource = null;
        HotkeyList.ItemsSource = _hotkeyRows;
    }

    private string GetHotkey(string prop) => (string)typeof(HotkeyConfig).GetProperty(prop)!.GetValue(_cfg.Hotkeys)!;
    private void SetHotkey(string prop, string value) => typeof(HotkeyConfig).GetProperty(prop)!.SetValue(_cfg.Hotkeys, value);

    internal static string KeyName(string key) => key switch
    {
        "XButton1" => T("鼠标后侧键"),
        "XButton2" => T("鼠标前侧键"),
        "MiddleButton" => T("鼠标中键"),
        "" => T("未设置"),
        _ => key,
    };

    private void RebindHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HotkeyRow row }) return;
        if (_rebinding != null) _rebinding.Display = KeyName(GetHotkey(_rebinding.Key));
        _rebinding = row;
        row.Display = T("请按下新按键…");
    }

    private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Hotkeys = new HotkeyConfig();
        _cfg.Save();
        LoadHotkeys();
        LoadOverlaySettings();
        UpdateHero();
        _soundboardVm.RefreshWheel();
        Toast(T("快捷键已恢复默认"));
    }

    private void OnKey(string name, bool down)
    {
        if (_rebinding != null)
        {
            if (!down) return;
            if (name == "Escape") { _rebinding.Display = KeyName(GetHotkey(_rebinding.Key)); _rebinding = null; return; }
            // 同一个键不能绑两个动作
            foreach (var r in _hotkeyRows.Where(r => r != _rebinding && RawInputHotkeys.Matches(GetHotkey(r.Key), name)))
            {
                SetHotkey(r.Key, "");
                r.Display = KeyName("");
            }
            SetHotkey(_rebinding.Key, name);
            _rebinding.Display = KeyName(name);
            _rebinding = null;
            _cfg.Save();
            UpdateHero();
            LoadOverlaySettings();
            _soundboardVm.RefreshWheel();
            return;
        }

        var h = _cfg.Hotkeys;
        if (RawInputHotkeys.Matches(h.OverlayEdit, name))
        {
            if (down)
            {
                if (!_overlay.IsVisible) { _overlay.Show(); OverlayVisible.IsChecked = _cfg.Overlay.Visible = true; }
                _overlay.ToggleEditMode();
            }
            return;
        }
        if (HandleWheelKey(name, down)) return; // 语音轮盘：翻译没开也能用
        var engine = _engine;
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
    // 崩溃守护
    // =====================================================================

    private void StartWatchdog()
    {
        try
        {
            var exe = System.IO.Path.Combine(AppContext.BaseDirectory, "GVT.Watchdog.exe");
            if (!File.Exists(exe)) { Log.Warn("未找到 GVT.Watchdog.exe，崩溃时无法自动恢复原声。"); return; }
            var pid = Environment.ProcessId;
            _watchdogGraceful = new EventWaitHandle(false, EventResetMode.ManualReset, $"GVT_Watchdog_Graceful_{pid}");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--parent"); psi.ArgumentList.Add(pid.ToString());
            psi.ArgumentList.Add("--capture"); psi.ArgumentList.Add(_cfg.Receive.SourceDevice);
            psi.ArgumentList.Add("--render"); psi.ArgumentList.Add(_cfg.Receive.HeadphoneDevice);
            _watchdog = Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Warn("守护进程启动失败：" + ex.Message);
        }
    }

    private void StopWatchdog()
    {
        try { _watchdogGraceful?.Set(); } catch { }
        try { _watchdog?.WaitForExit(1000); } catch { }
        _watchdogGraceful?.Dispose();
        _watchdogGraceful = null;
        _watchdog = null;
    }

    // =====================================================================
    // 状态刷新 / 日志
    // =====================================================================

    private void OnLatency(LatencyRecord r)
    {
        RecordLatency(r);
        _timeline.Complete(r.Channel, r.Id, r.Outcome);
        AddLog(r.ToString());
        if (r.Outcome != "done" || r.EndToPlayMs == null) return;
        var list = r.Channel == "发送" ? _sendLat : _recvLat;
        list.Add(r.EndToPlayMs.Value);
        if (list.Count > 50) list.RemoveAt(0);
        var text = T("上一句 {0}s · 平均 {1}s", (r.EndToPlayMs.Value / 1000).ToString("F2"), (list.Average() / 1000).ToString("F2"));
        if (r.Channel == "发送") SendLatency.Text = text; else RecvLatency.Text = text;
    }

    private void AddLog(string line)
    {
        _logLines.Add(line);
        if (_logLines.Count > 500) _logLines.RemoveAt(0);
        LogEmpty.Visibility = Visibility.Collapsed;
        if (PageDiag.Visibility == Visibility.Visible)
        {
            LogList.ItemsSource = null;
            LogList.ItemsSource = _logLines;
            LogScroll.ScrollToEnd();
        }
    }

    private void SaveAudio_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Debug.SaveUtteranceAudio = SaveAudioCheck.IsChecked == true;
        _cfg.Save();
        Toast(_cfg.Debug.SaveUtteranceAudio ? T("下次开始翻译时会保存识别音频") : T("已关闭保存识别音频"));
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo("explorer.exe", Log.LogDirectory) { UseShellExecute = true });

    private static string StageText(ChannelStage s, bool enabled) => !enabled ? T("已关闭") : s switch
    {
        ChannelStage.Idle => T("待机"),
        ChannelStage.Listening => T("正在听"),
        ChannelStage.Processing => T("翻译中"),
        ChannelStage.Speaking => T("正在播放"),
        ChannelStage.Error => T("出错"),
        _ => T("已关闭"),
    };

    private void SetStage(Ellipse dot, TextBlock text, ChannelStage stage, bool enabled, string activeBrush)
    {
        text.Text = StageText(stage, enabled);
        bool busy = enabled && stage is ChannelStage.Listening or ChannelStage.Processing or ChannelStage.Speaking;
        dot.Tag = busy;
        dot.Fill = (Brush)FindResource(!enabled ? "B.Text3" : busy ? activeBrush : "B.Ok");
    }

    private void RefreshStatus()
    {
        var s = _engine?.GetStatus();
        UpdateCostTexts();
        if (s == null || !s.Running)
        {
            SendStage.Text = RecvStage.Text = T("未运行");
            SendDot.Tag = RecvDot.Tag = false;
            SendDot.Fill = RecvDot.Fill = (Brush)FindResource("B.Text3");
            MicMeter.Push(-120);
            SrcMeter.Push(-120);
            _overlay.SetStatus(false, false, false, false, false);
            return;
        }
        SetStage(SendDot, SendStage, s.PttDown ? ChannelStage.Listening : s.SendStage, s.SendEnabled, "B.Me");
        SetStage(RecvDot, RecvStage, s.ReceiveStage, s.ReceiveEnabled, "B.Mate");
        if (s.PttDown) SendStage.Text = T("录音中");
        if (s.HoldOriginal) RecvStage.Text = T("正在听原声");
        if (s.RawVoice) { SendStage.Text = T("原声直通"); SendDot.Tag = true; SendDot.Fill = (Brush)FindResource("B.Warn"); }
        MicMeter.Push(s.MicDb);
        SrcMeter.Push(s.SourceDb);
        SendToggle.IsChecked = _engine!.SendOn;
        ReceiveToggle.IsChecked = _engine.ReceiveOn;
        WarnText.Text = s.Warning ?? "";
        WarnBox.Visibility = string.IsNullOrEmpty(WarnText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ExtendBudgetBtn.Visibility = _engine.BudgetPaused ? Visibility.Visible : Visibility.Collapsed;
        _overlay.SetStatus(true, s.SendEnabled, s.PttDown, s.ReceiveEnabled, s.HoldOriginal);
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
        Say("接收", 2, "兄弟我在B点", "", "对方说的是中文，不播报");
        Say("发送", 2, "我们只做任务，不打人", "We're only doing contracts, not fighting.");
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Source, "I'm down by the stairs, can you res me?", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Translation, "我倒在楼梯那儿了，能拉我一下吗？", DateTime.Now) { AskedYou = true });
        _timeline.Apply(new SubtitleEvent("接收", 4, SubtitleKind.Speaker, "B", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 3, SubtitleKind.Partial, "where is the exfil", DateTime.Now));
        var tone = Enumerable.Range(0, 24000).Select(i => 0.1f * MathF.Sin(i * 0.05f)).ToArray();
        _timeline.AttachAudio("发送", 2, tone, 48000);
        _timeline.AttachAudio("接收", 1, tone, 48000);
        _timeline.Items.First(i => i.IsMe && i.Id == 2).IsPlaying = true;
        _timeline.Items.First(i => i.IsMate && i.Id == 2).HasFeedback = true;
        _timeline.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Speaker, "A", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 2, SubtitleKind.Speaker, "B", DateTime.Now));
        _timeline.Apply(new SubtitleEvent("接收", 3, SubtitleKind.Speaker, "A", DateTime.Now));
        _timeline.RenameSpeaker(_timeline.Session, "A", "Ryan");
    }
}
