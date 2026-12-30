using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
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
    /// <summary>Segoe MDL2 的图标码；网页按码换成对应的图标。</summary>
    public string Glyph { get; init; } = "";
    /// <summary>图标颜色：danger / warn / ok / me / mate / dim。</summary>
    public string Tone { get; init; } = "dim";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string ActionText { get; init; } = "";
    [WebUi.WebIgnore] public Action? Action { get; init; }
    private ICommand? _command;
    public ICommand? Command => Action == null ? null : _command ??= new RelayCommand(Action);
}

/// <summary>
/// 窗口外壳相关：新用户引导（开始前检查、一键安装环境、API Key 跳转）、花费上限、关闭方式、托盘。
/// </summary>
public partial class MainWindow
{
    private TrayIcon? _tray;
    private bool _exiting;
    /// <summary>当前提示卡是“开始前检查”时，修好一项就重新检查一次。</summary>
    private bool _noticeIsPreflight;
    private DispatcherTimerHolder? _noticeHide;

    // =====================================================================
    // 初始化
    // =====================================================================

    private void InitShell()
    {
        _shell.Notice.CloseCommand = new RelayCommand(HideNotice);
        _shell.Close.ConfirmCommand = new RelayCommand(ConfirmClose);
        _shell.Close.CancelCommand = new RelayCommand(HideCloseDialog);
        _shell.Budget.BillingCommand = new RelayCommand(() => OpenUrl(ServiceFailure.BillingUrl));
        UpdateBudgetTexts();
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

    private void GoToApiKey()
    {
        Navigate("setup");
        Ui("apiKey");
    }

    /// <summary>刚保存的 Key 马上试一下，不用等到开始翻译才发现填错了。</summary>
    private async Task CheckNewKeyAsync()
    {
        if (_host.Running || _checking != null || SecretStore.GetApiKey() is not { } key) return;
        _setupVm.Apply();
        if (await CheckServiceAsync(key, starting: false)) Toast(T("API Key 可以用"));
    }

    // =====================================================================
    // 安装环境
    // =====================================================================

    private async Task InstallEnvironmentAsync()
    {
        if (_setupVm.Installing) return;
        if (_host.Running) { Toast(T("请先停止翻译，再安装环境")); return; }
        _setupVm.InstallStatus = "";
        _setupVm.Installing = true;
        Toast(T("先从 VB-Audio 官网下载安装包，之后请在弹出的窗口里点“是”"));
        DriverInstaller.Result result;
        try { result = await DriverInstaller.InstallAsync(_cfg, new Progress<string>(s => _setupVm.InstallStatus = s)); }
        catch (Exception ex) { result = new(DriverInstaller.Outcome.Failed, ex.Message); }
        finally { _setupVm.Installing = false; }
        Log.Info("安装环境：" + result.Message);
        _setupVm.LoadDevices();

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
                    new() { Glyph = "", Tone = "dim", Title = T("再试一次"), Detail = T("会再弹出一次管理员授权。"), ActionText = T("重新安装"), Action = () => _ = InstallEnvironmentAsync() },
                }, preflight: false);
                break;
        }
    }

    private void ShowInstalledNotice(string message)
    {
        var rows = new List<NoticeRow>
        {
            new() { Glyph = "", Tone = "me", Title = T("游戏 / 语音软件的麦克风"), Detail = T("选 CABLE Output (VB-Audio Virtual Cable)") },
            new() { Glyph = "", Tone = "mate", Title = T("游戏 / 语音软件的语音输出"), Detail = T("选 Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)，游戏音效仍用你的耳机"),
                    ActionText = T("查看设置方法"), Action = () => { Navigate("setup"); Ui("guide"); } },
        };
        if (!SecretStore.HasApiKey)
            rows.Add(new() { Glyph = "", Tone = "warn", Title = T("还没有配置 API Key"), Detail = T("保存后就可以开始翻译了。"), ActionText = T("去配置"), Action = GoToApiKey });
        rows.Add(new() { Glyph = "\uE767", Tone = "me", Title = T("试音"), Detail = T("一步步确认麦克风、译音发送和队友声音都通了。"), ActionText = T("开始试音"), Action = OpenSoundCheck });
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
        if (!_host.Running) ShowFromTray(); // 没能开始：把窗口叫出来看提示卡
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
        var languages = _cfg.Languages;
        var fingerprint = string.Join("|", key.GetHashCode(), _cfg.DashScope.LlmModel, _cfg.Send.AsrModel, _cfg.Receive.AsrModel,
            languages.Speak, languages.Send, languages.Mate, languages.Hear, _cfg.Send.VoiceFor(languages.Send), _cfg.Receive.VoiceFor(languages.Hear));
        if (starting && fingerprint == _checkedFor && DateTime.UtcNow - _checkedAt < CheckValidFor) return true;
        var cts = new CancellationTokenSource();
        _checking = cts;
        if (starting) _homeVm.HeroTitle = T("正在检查 Key 和网络…");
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
            _homeVm.Refresh();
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
            Tone = p.Blocking ? "danger" : "warn",
            Title = p.Title,
            Detail = p.Detail,
            ActionText = p.Kind == FailureKind.KeyInvalid ? T("去配置") : ServiceFailure.Url(p.Kind) != null ? T("去处理") : p.Kind == FailureKind.Other ? T("去选择") : "",
            Action = p.Kind == FailureKind.KeyInvalid ? GoToApiKey
                : ServiceFailure.Url(p.Kind) is { } url ? () => OpenUrl(url)
                : p.Kind == FailureKind.Other ? () => Navigate("voice") : null,
        }).ToList();
        if (starting && !blocking)
            rows.Add(new() { Glyph = "\uE768", Tone = "dim", Title = T("仍然开始"), Detail = T("能用的部分照常工作；网络恢复后会自动继续。"), ActionText = T("开始"), Action = () => { Navigate("home"); _ = StartEngineAsync(skipCheck: true); } });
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

    private void OpenSoundCheck()
    {
        if (_host.Running) { Toast(T("请先停止翻译，再试音")); return; }
        _setupVm.Apply();
        // 设备都没装好、没选对时，先把这些处理好（没填 Key 不影响试音）
        var issues = EnvironmentCheck.Run(_cfg, hasApiKey: true);
        if (issues.Count > 0)
        {
            ShowNotice("danger", T("还不能试音"), T("发现 {0} 个问题，处理好后再试：", issues.Count), issues.Select(ToRow).ToList(), preflight: false);
            return;
        }
        HideNotice();
        _soundCheck.Open(_cfg);
    }

    private NoticeRow ToRow(EnvIssue i) => i.Fix switch
    {
        EnvFix.ApiKey => new() { Glyph = "", Tone = "danger", Title = i.Title, Detail = i.Detail, ActionText = T("去配置"), Action = GoToApiKey },
        EnvFix.InstallDrivers => new() { Glyph = "", Tone = "danger", Title = i.Title, Detail = i.Detail, ActionText = T("安装环境"), Action = () => { GoToDevices(); _ = InstallEnvironmentAsync(); } },
        _ => new() { Glyph = "", Tone = "warn", Title = i.Title, Detail = i.Detail, ActionText = T("去选择"), Action = GoToDevices },
    };

    private void GoToDevices()
    {
        Navigate("setup");
        Ui("devices");
    }

    /// <summary>提示卡是开始前检查时：配置有变化就重新检查，修好的项目去掉，全部修好显示“可以开始了”。</summary>
    private void RecheckNotice()
    {
        if (!_noticeIsPreflight || !_shell.Notice.IsOpen) return;
        var issues = EnvironmentCheck.Run(_cfg, SecretStore.HasApiKey);
        if (issues.Count > 0)
        {
            _shell.Notice.Sub = T("还有 {0} 个问题，处理好后再点开始：", issues.Count);
            _shell.Notice.Rows = issues.Select(ToRow).ToList();
            return;
        }
        ShowNotice("ok", T("都准备好了"), T("可以开始翻译了。"), new List<NoticeRow>
        {
            new() { Glyph = "", Tone = "ok", Title = T("开始翻译"), Detail = T("之后也可以按控制台的开始按钮。"), ActionText = T("开始"), Action = () => { Navigate("home"); _ = StartEngineAsync(); } },
            new() { Glyph = "\uE767", Tone = "me", Title = T("第一次用，先试音"), Detail = T("一步步确认麦克风、译音发送和队友声音都通了。"), ActionText = T("开始试音"), Action = OpenSoundCheck },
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
        ShowNotice("warn", T("有文件损坏，已自动处理"), T("可能由断电或崩溃导致，损坏文件已另存到同一文件夹。"), list.Select(r => new NoticeRow
        {
            Glyph = "\uE7BA",
            Tone = "warn",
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

    /// <summary>kind：danger / warn / ok。</summary>
    private void ShowNotice(string kind, string title, string sub, List<NoticeRow> rows, bool preflight)
    {
        _noticeHide?.Stop();
        _noticeIsPreflight = preflight;
        _noticeIsService = false;
        var n = _shell.Notice;
        (n.Kind, n.Title, n.Sub, n.Rows) = (kind, title, sub, rows);
        n.IsOpen = true;
    }

    private void HideNotice()
    {
        _noticeHide?.Stop();
        _noticeIsPreflight = _noticeIsService = false;
        _shell.Notice.IsOpen = false;
    }

    // =====================================================================
    // 花费上限
    // =====================================================================

    private void SetBudget(double yuan)
    {
        _cfg.Budget.SessionBudgetYuan = yuan;
        _cfg.Save();
        UpdateBudgetTexts();
        _host.Engine?.ResumeIfBudgetAllows();
        Toast(yuan <= 0 ? T("单次花费上限：不限") : T("单次花费上限：¥{0}", yuan.ToString("0.##")));
    }

    internal static string DescribeBudget(double v) => v <= 0 ? T("不限") : $"¥{v:0.##}";

    private void UpdateBudgetTexts()
    {
        _shell.Budget.Value = _cfg.Budget.SessionBudgetYuan;
        _shell.Budget.LimitText = T("单次上限 {0}", DescribeBudget(_cfg.Budget.SessionBudgetYuan));
        UpdateCostTexts();
    }

    /// <summary>花费卡：本次和今天花了多少；点开后还有本月和各环节的明细。</summary>
    private void UpdateCostTexts()
    {
        var today = _ledger.Today;
        var month = _ledger.ThisMonth;
        var b = _shell.Budget;
        double limit = _cfg.Budget.SessionBudgetYuan;
        if (_host.Engine is { } e)
        {
            b.Cost = T("本次 ¥{0} · 今天 ¥{1}", Yuan(e.Usage.CostYuan), Yuan(today.Total));
            b.Session = "¥" + Yuan(e.Usage.CostYuan);
            b.Used = limit > 0 ? Math.Round(Math.Clamp(e.Usage.CostYuan / limit, 0, 1), 3) : 0;
        }
        else
        {
            b.Cost = T("今天 ¥{0}", Yuan(today.Total));
            b.Session = "—";
            b.Used = 0;
        }
        b.Today = "¥" + Yuan(today.Total);
        b.Month = "¥" + Yuan(month.Total);
        b.Detail = T("本月：识别 ¥{0} · 翻译 ¥{1} · 合成 ¥{2}", Yuan(month.Asr), Yuan(month.Translate), Yuan(month.Speech));
    }

    /// <summary>几分钱的时候多显示一位，几块钱以上两位就够。</summary>
    private static string Yuan(double v) => v.ToString(v >= 1 || v == 0 ? "F2" : "F3", System.Globalization.CultureInfo.InvariantCulture);

    // =====================================================================
    // 关闭方式与托盘
    // =====================================================================

    private void InitTray()
    {
        _tray = new TrayIcon
        {
            GetState = () =>
            {
                var s = _host.Engine?.GetStatus();
                return new TrayIcon.MenuState
                {
                    Running = _host.Running,
                    SendOn = s?.SendEnabled ?? _cfg.Send.Enabled,
                    ReceiveOn = s?.ReceiveEnabled ?? _cfg.Receive.Enabled,
                    OverlayOn = _overlay.IsVisible,
                    Languages = _cfg.Languages,
                };
            },
        };
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(ShowFromTray);
        _tray.PowerRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_host.Running) { StopEngine(); return; }
            _ = StartFromTrayAsync();
        });
        _tray.SendToggleRequested += () => Dispatcher.BeginInvoke(() => _host.Engine?.ToggleSend());
        _tray.ReceiveToggleRequested += () => Dispatcher.BeginInvoke(() => _host.Engine?.ToggleReceive());
        _tray.OverlayToggleRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _cfg.Overlay.Visible = !_overlay.IsVisible;
            if (_cfg.Overlay.Visible) _overlay.Show(); else _overlay.Hide();
            _overlayVm.Sync();
            _cfg.Save();
        });
        _tray.LanguageRequested += (role, code) => Dispatcher.BeginInvoke(() => SetLanguageChoice(role, code));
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
        _shell.Close.Exit = false;
        _shell.Close.Remember = false;
        _shell.Close.IsOpen = true;
    }

    private void HideCloseDialog() => _shell.Close.IsOpen = false;

    private void ConfirmClose()
    {
        var action = _shell.Close.Exit ? CloseAction.Exit : CloseAction.MinimizeToTray;
        if (_shell.Close.Remember)
        {
            _cfg.General.CloseAction = action;
            _cfg.Save();
            _settingsVm.Sync();
        }
        HideCloseDialog();
        if (action == CloseAction.Exit) ExitApp(); else HideToTray();
    }

    private void HideToTray()
    {
        if (_tray == null) { ExitApp(); return; }
        Hide();
        SuspendWeb();
        if (!_cfg.General.TrayHintShown)
        {
            _tray.ShowHint(T("游戏双译仍在后台运行"), _host.Running ? T("翻译和快捷键照常工作。双击右下角的图标可以重新打开。") : T("双击右下角的图标可以重新打开，右键可以开始翻译或退出。"));
            _cfg.General.TrayHintShown = true;
            _cfg.Save();
        }
    }

    private void ShowFromTray()
    {
        ResumeWeb();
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
