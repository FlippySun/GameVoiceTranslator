using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>日志清理与自动更新。</summary>
public partial class MainWindow
{
    private readonly UpdateChecker _updater = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private ReleaseInfo? _release;
    private string? _downloaded;
    private CancellationTokenSource? _downloadCts;
    private bool _checkingUpdate;

    private void InitMaintenance()
    {
        int mb = _cfg.Debug.LogsMaxMb;
        (mb switch { 200 => Logs200, 1000 => Logs1000, 2000 => Logs2000, <= 0 => Logs0, _ => Logs500 }).IsChecked = true;
        VersionText.Text = T("当前版本 {0}", UpdateChecker.CurrentVersion.ToString(3));
        AutoUpdateCheck.IsChecked = _cfg.Update.AutoCheck;
        _ = CleanLogsAsync(silent: true);

        if (IsDebugShot) return;
        // 启动 10 秒后检查一次，之后每小时看一眼距上次检查是否满 24 小时
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        first.Tick += (_, _) => { first.Stop(); _ = AutoCheckUpdateAsync(); };
        first.Start();
        _updateTimer.Tick += (_, _) => _ = AutoCheckUpdateAsync();
        _updateTimer.Start();
    }

    private static bool IsDebugShot => Environment.GetCommandLineArgs().Contains("--shot");

    // =====================================================================
    // 日志清理
    // =====================================================================

    private void LogsMax_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string s || !int.TryParse(s, out var mb)) return;
        _cfg.Debug.LogsMaxMb = mb;
        _cfg.Save();
        _ = CleanLogsAsync(silent: true);
    }

    private async void CleanLogs_Click(object sender, RoutedEventArgs e) => await CleanLogsAsync(silent: false);

    /// <summary>按设置的上限清理日志目录，并刷新占用显示。</summary>
    private async Task CleanLogsAsync(bool silent)
    {
        var dir = Log.LogDirectory;
        long max = _cfg.Debug.LogsMaxMb > 0 ? _cfg.Debug.LogsMaxMb * 1024L * 1024 : 0;
        var protect = new[] { Log.CurrentFile, _engine?.LatencyCsvPath };
        try
        {
            var r = await Task.Run(() => LogJanitor.Clean(dir, max, protect));
            LogsSizeText.Text = T("现在占用 {0} MB", LogJanitor.Mb(r.BytesAfter)) + (r.FilesDeleted > 0 ? T("，刚清理了 {0} 个旧文件", r.FilesDeleted) : "");
            if (!silent)
                Toast(max <= 0 ? T("当前设置为不限大小，没有清理")
                    : r.FilesDeleted > 0 ? T("已删除 {0} 个旧文件，释放 {1} MB", r.FilesDeleted, LogJanitor.Mb(r.BytesBefore - r.BytesAfter))
                    : T("没有超过上限，不需要清理"));
        }
        catch (Exception ex)
        {
            Log.Warn("日志清理失败：" + ex.Message);
            if (!silent) Toast(T("清理失败：") + ex.Message);
        }
    }

    // =====================================================================
    // 自动更新
    // =====================================================================

    private void AutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Update.AutoCheck = AutoUpdateCheck.IsChecked == true;
        _cfg.Save();
        if (_cfg.Update.AutoCheck) _ = AutoCheckUpdateAsync();
    }

    private async Task AutoCheckUpdateAsync()
    {
        if (!_cfg.Update.AutoCheck || _release != null) return;
        if (DateTime.UtcNow - _cfg.Update.LastCheckUtc < TimeSpan.FromHours(24)) return;
        await CheckUpdateAsync(manual: false);
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckUpdateAsync(manual: true);

    private async Task CheckUpdateAsync(bool manual)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        CheckUpdateBtn.IsEnabled = false;
        UpdateCheckText.Text = T("正在检查…");
        try
        {
            // 手动检查时不理会“跳过这个版本”
            var r = await _updater.CheckAsync(UpdateChecker.CurrentVersion, manual ? null : _cfg.Update.SkippedVersion);
            _cfg.Update.LastCheckUtc = DateTime.UtcNow;
            _cfg.Save();
            UpdateCheckText.Text = T("上次检查：{0}，", DateTime.Now.ToString("MM-dd HH:mm")) + (r == null ? T("已是最新版本") : T("有新版本 {0}", r.Version.ToString(3)));
            if (r == null) { if (manual) Toast(T("已是最新版本")); return; }
            Log.Info($"发现新版本 {r.Version.ToString(3)}");
            ShowUpdateBanner(r);
        }
        catch (Exception ex)
        {
            UpdateCheckText.Text = T("检查失败：") + ShortError(ex);
            Log.Warn("检查更新失败：" + ex.Message);
            if (manual) Toast(T("检查更新失败：") + ShortError(ex));
        }
        finally
        {
            _checkingUpdate = false;
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private static string ShortError(Exception ex) => ex switch
    {
        TaskCanceledException => T("连接 GitHub 超时"),
        System.Net.Http.HttpRequestException h when h.StatusCode is System.Net.HttpStatusCode.Forbidden => T("GitHub 暂时限制了访问，稍后再试"),
        System.Net.Http.HttpRequestException => T("连不上 GitHub"),
        _ => ex.Message,
    };

    private void ShowUpdateBanner(ReleaseInfo r)
    {
        _release = r;
        _downloaded = null;
        UpdateTitle.Text = T("发现新版本 {0}", r.Version.ToString(3));
        UpdateStatus.Text = T("当前 {0}。点“更新”会在后台下载并校验，装好后自动重新打开。", UpdateChecker.CurrentVersion.ToString(3));
        UpdateNotes.Text = string.IsNullOrWhiteSpace(r.Notes) ? T("（这个版本没有写更新说明）") : CleanMarkdown(r.Notes);
        UpdateNotesBox.Visibility = Visibility.Collapsed;
        UpdateProgress.Visibility = Visibility.Collapsed;
        SetUpdateButtons(go: T("更新"), goEnabled: true, skip: true, later: true, page: false);
        UpdateBanner.Visibility = Visibility.Visible;
    }

    /// <summary>Release 正文是 Markdown：去掉标题井号、加粗和链接语法，按纯文本显示。</summary>
    internal static string CleanMarkdown(string md)
    {
        var s = md.Replace("\r\n", "\n");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^#{1,6}\s*", "", System.Text.RegularExpressions.RegexOptions.Multiline);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\*\*(.+?)\*\*", "$1");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\s*[-*]\s+", "• ", System.Text.RegularExpressions.RegexOptions.Multiline);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"`([^`]+)`", "$1");
        return s.Trim();
    }

    private void SetUpdateButtons(string? go, bool goEnabled, bool skip, bool later, bool page)
    {
        UpdateGoBtn.Visibility = go == null ? Visibility.Collapsed : Visibility.Visible;
        if (go != null) UpdateGoBtn.Content = go;
        UpdateGoBtn.IsEnabled = goEnabled;
        UpdateSkipBtn.Visibility = skip ? Visibility.Visible : Visibility.Collapsed;
        UpdateLaterBtn.Visibility = later ? Visibility.Visible : Visibility.Collapsed;
        UpdatePageBtn.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNotes_Click(object sender, RoutedEventArgs e)
        => UpdateNotesBox.Visibility = UpdateNotesBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        UpdateBanner.Visibility = Visibility.Collapsed;
        // 稍后：今天不再提示（24 小时后自动检查时再说）
        _release = null;
    }

    private void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_release != null)
        {
            _cfg.Update.SkippedVersion = _release.Version.ToString(3);
            _cfg.Save();
            Toast(T("已跳过 {0}，有更新的版本时再提醒", _cfg.Update.SkippedVersion));
        }
        _downloadCts?.Cancel();
        UpdateBanner.Visibility = Visibility.Collapsed;
        _release = null;
    }

    private void UpdatePage_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_release?.PageUrl ?? UpdateChecker.ReleasesPage) { UseShellExecute = true }); }
        catch (Exception ex) { Toast(T("打不开浏览器：") + ex.Message); }
    }

    private async void UpdateGo_Click(object sender, RoutedEventArgs e)
    {
        if (_release == null) return;
        if (_downloaded != null) { InstallUpdate(); return; }

        _downloadCts = new CancellationTokenSource();
        SetUpdateButtons(go: T("正在下载…"), goEnabled: false, skip: false, later: true, page: false);
        UpdateLaterBtn.Content = T("取消");
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        var progress = new Progress<double>(p =>
        {
            UpdateProgress.Value = p;
            UpdateStatus.Text = T("正在下载安装包… {0}", p.ToString("P0"));
        });
        try
        {
            // 发布后安装包要过几分钟才传上来：之前检查时还没有安装包的话，下载前重新查一次
            if (_release.InstallerUrl == null || _release.ShaUrl == null)
            {
                var fresh = await _updater.CheckAsync(GVT.Core.Maintenance.UpdateChecker.CurrentVersion, null, _downloadCts.Token);
                if (fresh != null && fresh.Version >= _release.Version) _release = fresh;
            }
            _downloaded = await _updater.DownloadAsync(_release, progress, _downloadCts.Token);
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateLaterBtn.Content = T("稍后");
            RefreshInstallButton();
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested)
        {
            UpdateLaterBtn.Content = T("稍后");
        }
        catch (Exception ex)
        {
            Log.Warn("下载更新失败：" + ex.Message);
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateLaterBtn.Content = T("稍后");
            UpdateStatus.Text = T("下载失败：") + ShortError(ex) + T("。可以稍后再试，或者打开下载页手动安装。");
            SetUpdateButtons(go: T("重试"), goEnabled: true, skip: true, later: true, page: true);
        }
    }

    /// <summary>下载好之后：正在翻译时不打断，按钮显示“停止翻译后安装”。</summary>
    private void RefreshInstallButton()
    {
        if (_downloaded == null || UpdateBanner.Visibility != Visibility.Visible) return;
        bool running = _engine != null;
        UpdateStatus.Text = running
            ? T("安装包已下载并校验通过。正在翻译，不会打断；停止翻译后点“安装并重启”。")
            : T("安装包已下载并校验通过。安装大约需要半分钟，装好后会自动重新打开。");
        SetUpdateButtons(go: running ? T("停止翻译后安装") : T("安装并重启"), goEnabled: !running, skip: false, later: true, page: false);
    }

    private void InstallUpdate()
    {
        if (_downloaded == null || _engine != null) return;
        try
        {
            UpdateChecker.LaunchInstallerAfterExit(_downloaded);
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = T("无法启动安装：") + ex.Message;
            SetUpdateButtons(go: null, goEnabled: false, skip: false, later: true, page: true);
            return;
        }
        ExitApp();
    }
}
