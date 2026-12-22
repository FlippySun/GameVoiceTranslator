using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GVT.App.Controls;
using GVT.Core.Audio;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Setup;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>提示卡里的一行：图标、标题、说明、可选的跳转按钮。</summary>
public sealed class NoticeRow
{
    public string Glyph { get; init; } = "";
    public Brush GlyphBrush { get; init; } = Brushes.White;
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string ActionText { get; init; } = "";
    public Action? Action { get; init; }
    public Visibility ActionVisibility => Action == null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// 窗口外壳相关：新用户引导（开始前检查、一键安装环境、API Key 跳转）、花费上限、关闭方式、托盘。
/// </summary>
public partial class MainWindow
{
    private const string ApiKeyUrl = "https://bailian.console.aliyun.com/cn-beijing/settings/api-key";

    private TrayIcon? _tray;
    private bool _exiting;
    private bool _installing;
    /// <summary>当前提示卡是“开始前检查”时，修好一项就重新检查一次。</summary>
    private bool _noticeIsPreflight;
    private DispatcherTimerHolder? _noticeHide;

    // =====================================================================
    // 初始化
    // =====================================================================

    private void InitShell()
    {
        PopupBudget.Changed += SetBudget;
        DiagBudget.Changed += SetBudget;
        UpdateBudgetTexts();
        (_cfg.General.CloseAction switch { CloseAction.MinimizeToTray => CloseTray, CloseAction.Exit => CloseExit, _ => CloseAsk }).IsChecked = true;
        foreach (var box in new[] { MicCombo, SendOutCombo, SourceCombo, HeadphoneCombo })
            box.SelectionChanged += (_, _) => { if (!_loading && !_installing) { ApplyFormToConfig(); RecheckNotice(); } };
        PreviewKeyDown += OnShellKeyDown;
        Application.Current.SessionEnding += (_, _) => _exiting = true;
        if (!Environment.GetCommandLineArgs().Contains("--shot")) InitTray();
    }

    /// <summary>另一个实例启动时会触发这个事件：把窗口叫出来。</summary>
    public void ListenForShowRequests(string eventName)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        var t = new Thread(() =>
        {
            while (ev.WaitOne()) Dispatcher.BeginInvoke(ShowFromTray);
        }) { IsBackground = true, Name = "ShowRequests" };
        t.Start();
    }

    // =====================================================================
    // API Key
    // =====================================================================

    private void CreateKey_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(ApiKeyUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Toast(T("打不开浏览器：") + ex.Message); }
    }

    private void GoToApiKey()
    {
        NavSetup.IsChecked = true;
        Dispatcher.BeginInvoke(() => { ApiKeyBox.Focus(); ApiKeyBox.BringIntoView(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // =====================================================================
    // 安装环境
    // =====================================================================

    private void UpdateEnvStatus(EnvironmentCheck.DriverState d)
    {
        bool missing = !d.AllInstalled;
        InstallEnvBtn.Visibility = missing || _installing ? Visibility.Visible : Visibility.Collapsed;
        RefreshDevicesBtn.Visibility = missing || _installing ? Visibility.Collapsed : Visibility.Visible;
        EnvMissingBox.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        if (missing)
        {
            var names = new List<string>();
            if (!d.SendCable) names.Add("VB-CABLE");
            if (!d.RecvCable) names.Add("Hi-Fi Cable");
            EnvMissingText.Text = T("缺少虚拟声卡 {0}。点右上角“安装环境”一键装好（需要联网，会弹一次管理员授权）。", string.Join(T(" 和 "), names));
        }
    }

    private async void InstallEnv_Click(object sender, RoutedEventArgs e) => await InstallEnvironmentAsync();

    private async Task InstallEnvironmentAsync()
    {
        if (_installing) return;
        if (_engine != null) { Toast(T("请先停止翻译，再安装环境")); return; }
        _installing = true;
        InstallEnvBtn.IsEnabled = false;
        InstallEnvText.Text = T("正在安装…");
        InstallEnvIcon.Text = "";
        var spin = new RotateTransform();
        InstallEnvIcon.RenderTransformOrigin = new Point(0.5, 0.5);
        InstallEnvIcon.RenderTransform = spin;
        spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        Toast(T("先从 VB-Audio 官网下载安装包，之后请在弹出的窗口里点“是”"));
        DriverInstaller.Result result;
        try { result = await DriverInstaller.InstallAsync(_cfg, new Progress<string>(s => InstallEnvText.Text = s)); }
        catch (Exception ex) { result = new(DriverInstaller.Outcome.Failed, ex.Message); }
        finally
        {
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            InstallEnvIcon.Text = "";
            InstallEnvText.Text = T("安装环境");
            InstallEnvBtn.IsEnabled = true;
            _installing = false;
        }
        Log.Info("安装环境：" + result.Message);
        _loading = true;
        LoadDevices();
        _loading = false;

        switch (result.Outcome)
        {
            case DriverInstaller.Outcome.Cancelled:
                Toast(result.Message);
                break;
            case DriverInstaller.Outcome.Installed:
                ShowInstalledNotice(result.Message);
                break;
            case DriverInstaller.Outcome.NeedsRestart:
                ShowNotice("warn", T("还差一步：重启电脑"), result.Message, new List<NoticeRow>(), preflight: false);
                break;
            default:
                ShowNotice("danger", T("安装没有完成"), result.Message, new List<NoticeRow>
                {
                    new() { Glyph = "", GlyphBrush = Res("B.Text2"), Title = T("再试一次"), Detail = T("会再弹出一次管理员授权。"), ActionText = T("重新安装"), Action = () => _ = InstallEnvironmentAsync() },
                }, preflight: false);
                break;
        }
    }

    private void ShowInstalledNotice(string message)
    {
        var rows = new List<NoticeRow>
        {
            new() { Glyph = "", GlyphBrush = Res("B.Me"), Title = T("游戏 / 语音软件的麦克风"), Detail = T("选 CABLE Output (VB-Audio Virtual Cable)") },
            new() { Glyph = "", GlyphBrush = Res("B.Mate"), Title = T("游戏 / 语音软件的语音输出"), Detail = T("选 Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)，游戏音效仍用你的耳机"),
                    ActionText = T("查看设置方法"), Action = () => { NavSetup.IsChecked = true; Dispatcher.BeginInvoke(() => GuideCard.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded); } },
        };
        if (!SecretStore.HasApiKey)
            rows.Add(new() { Glyph = "", GlyphBrush = Res("B.Warn"), Title = T("还没有配置 API Key"), Detail = T("保存后就可以开始翻译了。"), ActionText = T("去配置"), Action = GoToApiKey });
        rows.Add(new() { Glyph = "\uE767", GlyphBrush = Res("B.Me"), Title = T("试音"), Detail = T("一步步确认麦克风、译音发送和队友声音都通了。"), ActionText = T("开始试音"), Action = OpenSoundCheck });
        ShowNotice("ok", T("环境已装好"), message + T("最后在游戏和语音软件里选好下面两项："), rows, preflight: false);
    }

    // =====================================================================
    // 开始前检查
    // =====================================================================

    /// <summary>检查开始翻译的条件；有问题就弹提示卡并返回 false。</summary>
    private bool Preflight()
    {
        var issues = EnvironmentCheck.Run(_cfg, SecretStore.HasApiKey);
        if (issues.Count == 0) { if (_noticeIsPreflight) HideNotice(); return true; }
        ShowNotice("danger", T("还不能开始翻译"), T("发现 {0} 个问题，处理好后再点开始：", issues.Count), issues.Select(ToRow).ToList(), preflight: true);
        return false;
    }

    private async Task StartFromTrayAsync()
    {
        await StartEngineAsync();
        if (_engine == null) ShowFromTray(); // 没能开始：把窗口叫出来看提示卡
    }

    private CancellationTokenSource? _checking;
    private DateTime _checkedAt;
    private string _checkedFor = "";
    /// <summary>检查通过后这么久之内再开始，不重复检查（设置没变的话）。</summary>
    private static readonly TimeSpan CheckValidFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 真的用一遍识别、翻译、合成，能用才返回 true。查出问题就弹提示卡；不是非处理不可的，可以选“仍然开始”。
    /// 查的过程中再点一次开始按钮就是取消。
    /// </summary>
    private async Task<bool> CheckServiceAsync(string key, bool starting)
    {
        // 用到的 Key、模型、音色变了就要重新查
        var fingerprint = string.Join("|", key.GetHashCode(), _cfg.DashScope.LlmModel, _cfg.Send.AsrModel, _cfg.Receive.AsrModel, _cfg.Send.Voice, _cfg.Receive.Voice);
        if (starting && fingerprint == _checkedFor && DateTime.UtcNow - _checkedAt < CheckValidFor) return true;
        var cts = new CancellationTokenSource();
        _checking = cts;
        if (starting) HeroTitle.Text = T("正在检查 Key 和网络…");
        List<ServiceProblem> problems;
        try
        {
            var services = new DashScopeServices(_cfg.DashScope, key, _terms.Current);
            problems = await ServiceCheck.RunAsync(services, _cfg, cts.Token);
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            _checking = null;
            UpdateHero();
        }
        if (problems.Count == 0)
        {
            (_checkedFor, _checkedAt) = (fingerprint, DateTime.UtcNow);
            if (_noticeIsService) HideNotice();
            return true;
        }
        ShowServiceProblems(problems, starting);
        return false;
    }

    private bool _noticeIsService;

    private void ShowServiceProblems(List<ServiceProblem> problems, bool starting)
    {
        bool blocking = problems.Any(p => p.Blocking);
        var rows = problems.Select(p => new NoticeRow
        {
            Glyph = "\uE7BA",
            GlyphBrush = Res(p.Blocking ? "B.Danger" : "B.Warn"),
            Title = p.Title,
            Detail = p.Detail,
            ActionText = p.Kind == FailureKind.KeyInvalid ? T("去配置") : ServiceFailure.Url(p.Kind) != null ? T("去处理") : p.Kind == FailureKind.Other ? T("去选择") : "",
            Action = p.Kind == FailureKind.KeyInvalid ? GoToApiKey
                : ServiceFailure.Url(p.Kind) is { } url ? () => OpenUrl(url)
                : p.Kind == FailureKind.Other ? () => NavVoice.IsChecked = true : null,
        }).ToList();
        if (starting && !blocking)
            rows.Add(new() { Glyph = "\uE768", GlyphBrush = Res("B.Text2"), Title = T("仍然开始"), Detail = T("能用的部分照常工作；网络恢复后会自动继续。"), ActionText = T("开始"), Action = () => { NavHome.IsChecked = true; _ = StartEngineAsync(skipCheck: true); } });
        ShowNotice(blocking ? "danger" : "warn", blocking ? T("还不能开始翻译") : T("有的功能现在用不了"), "", rows, preflight: false);
        _noticeIsService = true;
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Toast(T("打不开浏览器：") + ex.Message); }
    }

    // =====================================================================
    // 试音
    // =====================================================================

    private void SoundCheck_Click(object sender, RoutedEventArgs e) => OpenSoundCheck();

    private void OpenSoundCheck()
    {
        if (_engine != null) { Toast(T("请先停止翻译，再试音")); return; }
        ApplyFormToConfig();
        // 设备都没装好、没选对时，先把这些处理好（没填 Key 不影响试音）
        var issues = EnvironmentCheck.Run(_cfg, hasApiKey: true);
        if (issues.Count > 0)
        {
            ShowNotice("danger", T("还不能试音"), T("发现 {0} 个问题，处理好后再试：", issues.Count), issues.Select(ToRow).ToList(), preflight: false);
            return;
        }
        HideNotice();
        SoundCheckView.Open(_cfg);
    }

    private NoticeRow ToRow(EnvIssue i) => i.Fix switch
    {
        EnvFix.ApiKey => new() { Glyph = "", GlyphBrush = Res("B.Danger"), Title = i.Title, Detail = i.Detail, ActionText = T("去配置"), Action = GoToApiKey },
        EnvFix.InstallDrivers => new() { Glyph = "", GlyphBrush = Res("B.Danger"), Title = i.Title, Detail = i.Detail, ActionText = T("安装环境"), Action = () => { GoToDevices(); _ = InstallEnvironmentAsync(); } },
        _ => new() { Glyph = "", GlyphBrush = Res("B.Warn"), Title = i.Title, Detail = i.Detail, ActionText = T("去选择"), Action = GoToDevices },
    };

    private void GoToDevices()
    {
        NavSetup.IsChecked = true;
        Dispatcher.BeginInvoke(() =>
        {
            DeviceCard.BringIntoView();
            DeviceCard.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames = { new LinearDoubleKeyFrame(0.55, KeyTime.FromPercent(0.25)), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.5)), new LinearDoubleKeyFrame(0.55, KeyTime.FromPercent(0.75)), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)) },
                Duration = TimeSpan.FromMilliseconds(900),
            });
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>提示卡是开始前检查时：配置有变化就重新检查，修好的项目去掉，全部修好显示“可以开始了”。</summary>
    private void RecheckNotice()
    {
        if (!_noticeIsPreflight || NoticeBox.Visibility != Visibility.Visible) return;
        var issues = EnvironmentCheck.Run(_cfg, SecretStore.HasApiKey);
        if (issues.Count > 0)
        {
            NoticeSub.Text = T("还有 {0} 个问题，处理好后再点开始：", issues.Count);
            NoticeList.ItemsSource = issues.Select(ToRow).ToList();
            return;
        }
        ShowNotice("ok", T("都准备好了"), T("可以开始翻译了。"), new List<NoticeRow>
        {
            new() { Glyph = "", GlyphBrush = Res("B.Ok"), Title = T("开始翻译"), Detail = T("之后也可以按控制台的开始按钮。"), ActionText = T("开始"), Action = () => { NavHome.IsChecked = true; _ = StartEngineAsync(); } },
            new() { Glyph = "\uE767", GlyphBrush = Res("B.Me"), Title = T("第一次用，先试音"), Detail = T("一步步确认麦克风、译音发送和队友声音都通了。"), ActionText = T("开始试音"), Action = OpenSoundCheck },
        }, preflight: false);
        _noticeHide = DispatcherTimerHolder.Once(TimeSpan.FromSeconds(15), HideNotice);
    }

    // =====================================================================
    // 文件损坏后的恢复提示
    // =====================================================================

    /// <summary>启动时发现设置 / 我的术语等文件坏了、已经自动处理：告诉用户恢复了什么（只显示一次）。</summary>
    private void ShowRecoveries()
    {
        var list = SafeFile.TakeRecoveries();
        if (list.Count == 0) return;
        ShowNotice("warn", T("有文件损坏，已自动处理"), T("可能是上次断电或电脑崩溃造成的。坏掉的原文件另存在同一个文件夹里。"), list.Select(r => new NoticeRow
        {
            Glyph = "\uE7BA",
            GlyphBrush = Res("B.Warn"),
            Title = System.IO.Path.GetFileName(r.Path).ToLowerInvariant() switch
            {
                "config.json" => T("设置"),
                "my-terms.json" => T("我的术语"),
                "soundboard.json" => T("语音包列表"),
                "usage.json" => T("花费记录"),
                var other => other,
            },
            Detail = r.Kind switch
            {
                RecoveryKind.Backup => T("已用上一次保存的备份恢复，最多丢失最后一次改动。"),
                RecoveryKind.Partial => T("有几项填错了，这几项已恢复默认，其余保留。"),
                _ => T("没有可用的备份，已恢复默认。"),
            },
            ActionText = T("打开文件夹"),
            Action = () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{r.DamagedCopy ?? r.Path}\"") { UseShellExecute = true }),
        }).ToList(), preflight: false);
    }

    // =====================================================================
    // 提示卡
    // =====================================================================

    private Brush Res(string key) => (Brush)FindResource(key);

    /// <summary>kind：danger / warn / ok。</summary>
    private void ShowNotice(string kind, string title, string sub, List<NoticeRow> rows, bool preflight)
    {
        _noticeHide?.Stop();
        _noticeIsPreflight = preflight;
        _noticeIsService = false;
        var (glyph, fg, bg) = kind switch
        {
            "ok" => ("", "B.Ok", "B.OkSoft"),
            "warn" => ("", "B.Warn", "B.MateSoft"),
            _ => ("", "B.Danger", "B.DangerSoft"),
        };
        NoticeIcon.Text = glyph;
        NoticeIcon.Foreground = Res(fg);
        NoticeIconBox.Background = Res(bg);
        NoticeTitle.Text = title;
        NoticeSub.Text = sub;
        NoticeSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
        NoticeList.ItemsSource = rows;
        NoticeList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool wasVisible = NoticeBox.Visibility == Visibility.Visible;
        NoticeBox.Visibility = Visibility.Visible;
        if (!wasVisible)
        {
            NoticeBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            NoticeSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void HideNotice()
    {
        _noticeHide?.Stop();
        _noticeIsPreflight = _noticeIsService = false;
        if (NoticeBox.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => { if (NoticeBox.Opacity < 0.05) NoticeBox.Visibility = Visibility.Collapsed; };
        NoticeBox.BeginAnimation(OpacityProperty, fade);
        NoticeSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 12, TimeSpan.FromMilliseconds(180)));
    }

    private void NoticeClose_Click(object sender, RoutedEventArgs e) => HideNotice();

    private void NoticeAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NoticeRow row }) row.Action?.Invoke();
    }

    // =====================================================================
    // 花费上限
    // =====================================================================

    private void SideCard_Click(object sender, MouseButtonEventArgs e)
    {
        PopupBudget.Value = _cfg.Budget.SessionBudgetYuan;
        UpdateBudgetTexts();
        BudgetPopup.IsOpen = !BudgetPopup.IsOpen;
    }

    private void SetBudget(double yuan)
    {
        _cfg.Budget.SessionBudgetYuan = yuan;
        _cfg.Save();
        PopupBudget.Value = DiagBudget.Value = yuan;
        UpdateBudgetTexts();
        _engine?.ResumeIfBudgetAllows();
        Toast(yuan <= 0 ? T("单次花费上限：不限") : T("单次花费上限：¥{0}", yuan.ToString("0.##")));
    }

    private void UpdateBudgetTexts()
    {
        var limit = BudgetPicker.Describe(_cfg.Budget.SessionBudgetYuan);
        SideBudget.Text = T("单次上限 {0}", limit);
        DiagBudget.Value = _cfg.Budget.SessionBudgetYuan;
        UpdateCostTexts();
    }

    /// <summary>左下角：本次和今天花了多少；点开后还有本月和各环节的明细。</summary>
    private void UpdateCostTexts()
    {
        var today = _ledger.Today;
        SideCost.Text = _engine == null ? T("今天 ¥{0}", Yuan(today.Total)) : T("本次 ¥{0} · 今天 ¥{1}", Yuan(_engine.Usage.CostYuan), Yuan(today.Total));
        if (!BudgetPopup.IsOpen) return;
        var month = _ledger.ThisMonth;
        PopupSession.Text = _engine == null ? "—" : "¥" + Yuan(_engine.Usage.CostYuan);
        PopupToday.Text = "¥" + Yuan(today.Total);
        PopupMonth.Text = "¥" + Yuan(month.Total);
        PopupDetail.Text = T("本月：识别 ¥{0} · 翻译 ¥{1} · 合成 ¥{2}", Yuan(month.Asr), Yuan(month.Translate), Yuan(month.Speech));
    }

    /// <summary>几分钱的时候多显示一位，几块钱以上两位就够。</summary>
    private static string Yuan(double v) => v.ToString(v >= 1 || v == 0 ? "F2" : "F3", System.Globalization.CultureInfo.InvariantCulture);

    private void OpenBilling_Click(object sender, RoutedEventArgs e) => OpenUrl(ServiceFailure.BillingUrl);

    // =====================================================================
    // 关闭方式与托盘
    // =====================================================================

    private void InitTray()
    {
        _tray = new TrayIcon
        {
            GetState = () =>
            {
                var s = _engine?.GetStatus();
                return new TrayIcon.MenuState
                {
                    Running = _engine != null,
                    SendOn = s?.SendEnabled ?? _cfg.Send.Enabled,
                    ReceiveOn = s?.ReceiveEnabled ?? _cfg.Receive.Enabled,
                    OverlayOn = _overlay.IsVisible,
                };
            },
        };
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(ShowFromTray);
        _tray.PowerRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_engine != null) { StopEngine(); return; }
            _ = StartFromTrayAsync();
        });
        _tray.SendToggleRequested += () => Dispatcher.BeginInvoke(() => _engine?.ToggleSend());
        _tray.ReceiveToggleRequested += () => Dispatcher.BeginInvoke(() => _engine?.ToggleReceive());
        _tray.OverlayToggleRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _cfg.Overlay.Visible = !_overlay.IsVisible;
            if (_cfg.Overlay.Visible) _overlay.Show(); else _overlay.Hide();
            OverlayVisible.IsChecked = _cfg.Overlay.Visible;
            _cfg.Save();
        });
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(ExitApp);
        _tray.SetRunning(false);
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || _tray == null) { Shutdown(); return; }
        e.Cancel = true;
        RequestClose();
    }

    private void RequestClose()
    {
        switch (_cfg.General.CloseAction)
        {
            case CloseAction.MinimizeToTray: HideToTray(); break;
            case CloseAction.Exit: ExitApp(); break;
            default: ShowCloseDialog(); break;
        }
    }

    private void ShowCloseDialog()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ChoiceTray.IsChecked = true;
        ChoiceRemember.IsChecked = false;
        CloseDialog.Visibility = Visibility.Visible;
        CloseDialog.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        CloseScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        CloseScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        ChoiceTray.Focus();
    }

    private void HideCloseDialog() => CloseDialog.Visibility = Visibility.Collapsed;

    private void CloseCancel_Click(object sender, RoutedEventArgs e) => HideCloseDialog();

    private void CloseConfirm_Click(object sender, RoutedEventArgs e)
    {
        var action = ChoiceExit.IsChecked == true ? CloseAction.Exit : CloseAction.MinimizeToTray;
        if (ChoiceRemember.IsChecked == true)
        {
            _cfg.General.CloseAction = action;
            _cfg.Save();
            (action == CloseAction.Exit ? CloseExit : CloseTray).IsChecked = true;
        }
        HideCloseDialog();
        if (action == CloseAction.Exit) ExitApp(); else HideToTray();
    }

    private void OnShellKeyDown(object sender, KeyEventArgs e)
    {
        if (CloseDialog.Visibility != Visibility.Visible) return;
        if (e.Key == Key.Escape) { HideCloseDialog(); e.Handled = true; }
        else if (e.Key == Key.Enter) { CloseConfirm_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private void CloseAction_Click(object sender, RoutedEventArgs e)
    {
        _cfg.General.CloseAction = CloseTray.IsChecked == true ? CloseAction.MinimizeToTray : CloseExit.IsChecked == true ? CloseAction.Exit : CloseAction.Ask;
        _cfg.Save();
    }

    private void HideToTray()
    {
        if (_tray == null) { ExitApp(); return; }
        BudgetPopup.IsOpen = false;
        Hide();
        if (!_cfg.General.TrayHintShown)
        {
            _tray.ShowHint(T("游戏双译仍在后台运行"), _engine != null ? T("翻译和快捷键照常工作。双击右下角的图标可以重新打开。") : T("双击右下角的图标可以重新打开，右键可以开始翻译或退出。"));
            _cfg.General.TrayHintShown = true;
            _cfg.Save();
        }
    }

    private void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false; // 确保来到最前面
        Focus();
    }

    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    private void DisposeTray()
    {
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>一次性计时器。</summary>
    private sealed class DispatcherTimerHolder
    {
        private readonly System.Windows.Threading.DispatcherTimer _t;
        private DispatcherTimerHolder(TimeSpan after, Action a)
        {
            _t = new System.Windows.Threading.DispatcherTimer { Interval = after };
            _t.Tick += (_, _) => { _t.Stop(); a(); };
            _t.Start();
        }
        public static DispatcherTimerHolder Once(TimeSpan after, Action a) => new(after, a);
        public void Stop() => _t.Stop();
    }
}

public partial class MainWindow
{
    /// <summary>调试截图：新用户引导相关的几个状态（模拟没装声卡、没配 Key）。</summary>
    private async Task ShootShellAsync(string dir)
    {
        string P(string n) => System.IO.Path.Combine(dir, n + ".png");
        NavSetup.IsChecked = true;
        UpdateKeyStatus(false);
        UpdateEnvStatus(new EnvironmentCheck.DriverState(false, true));
        await Task.Delay(600);
        SavePng(this, P("setup-missing"));
        SaveElementPng(TransCard, P("trans"));
        UpdateKeyStatus();
        LoadDevices();

        NavHome.IsChecked = true;
        var fakeCfg = new AppConfig();
        var issues = EnvironmentCheck.Run(fakeCfg, hasApiKey: false, render: new[] { "扬声器 (USB Audio)" }, capture: new[] { "麦克风 (USB Audio)" }, defaultRender: "扬声器 (USB Audio)", defaultCapture: "麦克风 (USB Audio)");
        ShowNotice("danger", T("还不能开始翻译"), T("发现 {0} 个问题，处理好后再点开始：", issues.Count), issues.Select(ToRow).ToList(), preflight: false);
        await Task.Delay(600);
        SavePng(this, P("notice"));
        ShowInstalledNotice(T("虚拟声卡已装好，软件里的设备也已自动选好。"));
        await Task.Delay(400);
        SavePng(this, P("notice-installed"));
        HideNotice();

        ShowServiceProblems(ServiceCheck.Summarize([(T("翻译"), FailureKind.Arrears, "")]), starting: true);
        await Task.Delay(400);
        SavePng(this, P("notice-arrears"));
        ShowServiceProblems(ServiceCheck.Summarize([(T("翻译"), FailureKind.None, ""), (T("英文译音"), FailureKind.Other, "InvalidParameter: TTS speak operation failed")]), starting: true);
        await Task.Delay(400);
        SavePng(this, P("notice-voice"));
        HideNotice();
        await Task.Delay(300);
        for (int i = 0; i < 3; i++)
        {
            SoundCheckView.ShowDemo(i);
            await Task.Delay(300);
            SavePng(this, P("soundcheck" + (i + 1)));
        }
        SoundCheckView.Close();

        ShowCloseDialog();
        await Task.Delay(500);
        SavePng(this, P("close"));
        HideCloseDialog();

        BudgetPopup.IsOpen = true;
        await Task.Delay(500);
        if (BudgetPopup.Child is FrameworkElement pop) SaveElementPng(pop, P("budget"));
        BudgetPopup.IsOpen = false;

        // 说明气泡：直接打开“队友原声”旁问号的气泡
        NavHome.IsChecked = true;
        await Task.Delay(300);
        var tip = new ToolTip { Content = ListenTip.ToolTip, PlacementTarget = ListenTip };
        tip.IsOpen = true;
        await Task.Delay(400);
        SaveElementPng(tip, P("tooltip"));
        tip.IsOpen = false;
    }

    private static void SaveElementPng(FrameworkElement el, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(el);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(el.ActualWidth * dpi.DpiScaleX), (int)(el.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("B.Bg"), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }
}
