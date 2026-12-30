using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GVT.App.Models;
using GVT.App.WebUi;
using GVT.Core.Config;
using GVT.Core.Localization;
using GVT.Core.Pipeline;
using Microsoft.Web.WebView2.Core;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>网页界面：加载 wwwroot、接数据桥、处理只有窗口能做的事（拖动、缩放、拖进来的文件）。</summary>
public partial class MainWindow
{
    private const string WebHost = "app.gvt";
    private const string WebOrigin = $"https://{WebHost}/";
    private const string RuntimeUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

    private static readonly string[] Styles = ["glass", "aurora", "minimal"];

    private readonly Bridge _bridge;
    private readonly TaskCompletionSource _webReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (double Mic, double Source) _lastLevels;

    private void InitShellState()
    {
        _shell.Language = Loc.Instance.Language;
        _shell.SkipIntro = IsDebugShot;
        _shell.Version = UpdateCheckerVersion;
        _shell.UiStyle = Styles.Contains(_cfg.General.UiStyle) ? _cfg.General.UiStyle : "glass";
        _shell.UiMode = _cfg.General.UiMode == "light" ? "light" : "dark";
        _shell.SideStatus = _homeVm.SideStatus;
        ApplyWindowBackground();
    }

    private static string UpdateCheckerVersion => GVT.Core.Maintenance.UpdateChecker.CurrentVersion.ToString(3);

    private void InitWeb() => _ = InitWebAsync();

    /// <summary>WebView2 的缓存目录。放在本机目录（不随账户漫游）；指定了配置目录时（截图、开发）跟着它。</summary>
    private static string WebDataDirectory
        => Environment.GetEnvironmentVariable("GVT_CONFIG_DIR") is { Length: > 0 } dir
            ? Path.Combine(dir, "webview")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameVoiceTranslator", "webview");

    private async Task InitWebAsync()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!File.Exists(Path.Combine(root, "index.html")))
        {
            ShowWebFailure(T("界面文件缺失，请重新安装游戏双译。"), null);
            return;
        }
        try
        {
            View.DefaultBackgroundColor = ToDrawing(BackgroundColor);
            var env = await CoreWebView2Environment.CreateAsync(null, WebDataDirectory);
            await View.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            Log.Error("界面加载失败：" + ex);
            ShowWebFailure(T("界面需要 Microsoft Edge WebView2 运行时，但它没有装好或打不开：{0}", ex.Message), RuntimeUrl);
            return;
        }

        var core = View.CoreWebView2;
        var s = core.Settings;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsNonClientRegionSupportEnabled = true; // 网页里的标题栏可以拖动窗口、双击最大化
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("GVT_DEVTOOLS") == "1";
        core.SetVirtualHostNameToFolderMapping(WebHost, root, CoreWebView2HostResourceAccessKind.DenyCors);
        // 只显示自己的页面
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(WebOrigin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, e) =>
        {
            Log.Error($"界面进程出错：{e.ProcessFailedKind} {e.Reason}");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                Dispatcher.BeginInvoke(() => core.Reload());
        };
        RegisterBridge();
        core.Navigate(WebOrigin + "index.html");
    }

    private void RegisterBridge()
    {
        _bridge.AddRoot("shell", _shell);
        _bridge.AddRoot("home", _homeVm);
        _bridge.AddRoot("setup", _setupVm);
        _bridge.AddRoot("voice", _voiceVm);
        _bridge.AddRoot("terms", _termsVm);
        _bridge.AddRoot("soundboard", _soundboardVm);
        _bridge.AddRoot("overlay", _overlayVm);
        _bridge.AddRoot("data", _data);
        _bridge.AddRoot("settings", _settingsVm);
        _bridge.AddRoot("diag", _diagVm);
        _bridge.AddRoot("session", _sessionVm);
        _bridge.AddRoot("whatsNew", _whatsNewVm);
        _bridge.AddRoot("review", _review);
        _bridge.AddRoot("soundCheck", _soundCheck);

        _bridge.On("window", a =>
        {
            switch (a.GetString())
            {
                case "min": WindowState = WindowState.Minimized; break;
                case "max": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
                case "close": Close(); break;
            }
        });
        _bridge.On("resize", a => BeginResize(a.GetString() ?? ""));
        _bridge.On("nav", a => Navigate(a.GetString() ?? "home"));
        _bridge.On("theme", a =>
        {
            if (a.TryGetProperty("style", out var style) && Styles.Contains(style.GetString())) _cfg.General.UiStyle = _shell.UiStyle = style.GetString()!;
            if (a.TryGetProperty("mode", out var mode) && mode.GetString() is "dark" or "light") _cfg.General.UiMode = _shell.UiMode = mode.GetString()!;
            _cfg.Save();
            ApplyWindowBackground();
        });
        _bridge.On("strings", a => Loc.LoadTable(a.GetString() ?? "zh"));
        _bridge.On("saveKey", a => _setupVm.SaveKey(a.GetString() ?? ""));
        _bridge.On("speaker", a => { if (_bridge.Find<TimelineItem>(a) is { } item) _homeVm.PickSpeaker(item); });
        _bridge.On("budgetOpen", _ => UpdateBudgetTexts());
        _bridge.On("budget", a =>
        {
            var yuan = a.GetDouble();
            if (yuan == 0 || yuan is >= 0.5 and <= 1000) SetBudget(yuan);
        });
        _bridge.On("jsError", a => Log.Error("网页界面出错：" + a.GetString()));
        _bridge.On("escape", _ => { if (_shell.Close.IsOpen) HideCloseDialog(); });

        _homeVm.LevelsPushed += (mic, source) =>
        {
            var next = (Math.Round(Math.Max(mic, -90), 1), Math.Round(Math.Max(source, -90), 1));
            if (next == _lastLevels) return;
            _lastLevels = next;
            _bridge.Send("levels", new { mic = next.Item1, source = next.Item2 });
        };
        _bridge.Ready += () =>
        {
            _lastLevels = default;
            _bridge.Send("active", IsActive);
            _webReady.TrySetResult();
        };
        // 窗口不在前台（在打游戏）时停掉装饰动画
        Activated += (_, _) => _bridge.Send("active", true);
        Deactivated += (_, _) => _bridge.Send("active", false);
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(WebOrigin, StringComparison.OrdinalIgnoreCase)) return;
        var json = e.WebMessageAsJson;
        // 拖进语音包页的文件：网页拿不到完整路径，随消息附带的文件对象里才有
        var files = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).ToList();
        // 处理消息时可能弹出文件选择框：等这次回调返回了再做
        Dispatcher.BeginInvoke(() =>
        {
            if (files is { Count: > 0 }) _soundboardVm.AddFiles(files);
            else _bridge.Receive(json);
        });
    }

    private void PostToWeb(string json)
    {
        try { View.CoreWebView2?.PostWebMessageAsJson(json); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }

    /// <summary>让网页做一件一次性的事（聚焦输入框、滚动到某处）。</summary>
    private void Ui(string name, object? arg = null) => _bridge.Send("ui", new { name, arg });

    // ---------- 收进托盘 ----------

    private void SuspendWeb()
    {
        _bridge.Paused = true;
        if (View.CoreWebView2 is { } core) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
    }

    private void ResumeWeb()
    {
        if (View.CoreWebView2 is { } core) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        _bridge.Paused = false;
    }

    // ---------- 外观 ----------

    private Color BackgroundColor => (Color)ColorConverter.ConvertFromString((_shell.UiStyle, _shell.UiMode) switch
    {
        ("aurora", "light") => "#F3F5FB",
        ("aurora", _) => "#06070B",
        ("minimal", "light") => "#FFFFFF",
        ("minimal", _) => "#000000",
        (_, "light") => "#EEF1F8",
        _ => "#090B14",
    });

    private static System.Drawing.Color ToDrawing(Color c) => System.Drawing.Color.FromArgb(c.R, c.G, c.B);

    private void ApplyWindowBackground() => Background = new SolidColorBrush(BackgroundColor);

    private void ShowWebFailure(string message, string? url)
    {
        var text = url == null ? message : message + "\n\n" + T("点“确定”打开下载页面。");
        _webReady.TrySetException(new InvalidOperationException(message));
        if (IsDebugShot) { Log.Error(message); return; }
        if (MessageBox.Show(this, text, T("游戏双译"), url == null ? MessageBoxButton.OK : MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK && url != null)
            OpenUrl(url);
    }

    // ---------- 缩放窗口 ----------

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetMessagePos();

    /// <summary>网页边缘按下鼠标：交给 Windows 的缩放循环。</summary>
    private void BeginResize(string edge)
    {
        const int WM_NCLBUTTONDOWN = 0x00A1;
        int hit = edge switch { "w" => 10, "e" => 11, "n" => 12, "nw" => 13, "ne" => 14, "s" => 15, "sw" => 16, "se" => 17, _ => 0 };
        if (hit == 0 || WindowState != WindowState.Normal) return;
        ReleaseCapture();
        PostMessage(new WindowInteropHelper(this).Handle, WM_NCLBUTTONDOWN, hit, (IntPtr)GetMessagePos());
    }
}
