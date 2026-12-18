using System.Windows;
using System.Windows.Threading;
using GVT.App.Services;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>
/// 管理员权限检查：游戏（或反作弊）以管理员身份运行、而翻译软件没有时，Windows 不会把游戏里的按键交给翻译软件，
/// 按住说话键在游戏里就没反应。翻译运行时每 2 秒看一次前台程序，发现这种情况就提醒，并提供“以管理员身份重新打开”。
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _elevationTimer;
    /// <summary>这次运行里已经提醒过的程序（每个只提醒一次）。</summary>
    private readonly HashSet<string> _elevationWarned = new(StringComparer.OrdinalIgnoreCase);

    private void InitElevationCheck()
    {
        RunAsAdminCheck.IsChecked = _cfg.General.RunAsAdmin;
        if (Elevation.IsElevated) return;
        _elevationTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => CheckForegroundElevation(), Dispatcher);
        _elevationTimer.Start();
    }

    private void CheckForegroundElevation()
    {
        if (_engine == null) return;
        var name = Elevation.HigherForegroundProcess();
        if (name == null || !_elevationWarned.Add(name)) return;
        Log.Warn($"前台程序 {name} 以管理员身份运行，翻译软件没有：游戏里按快捷键收不到");
        _tray?.ShowHint(T("游戏里按快捷键可能没反应"),
            T("{0} 以管理员身份运行，翻译软件也要以管理员身份运行才能收到游戏里的按键。打开游戏双译窗口可以一键重新打开。", name));
        ShowNotice("warn", T("游戏里按快捷键可能没反应"),
            T("{0} 以管理员身份运行。Windows 不会把管理员程序里的按键交给普通权限的程序，所以按住说话键在游戏里收不到。", name),
            new()
            {
                new() { Glyph = "\uE7EF", GlyphBrush = Res("B.Warn"), Title = T("以管理员身份重新打开"), Detail = T("会弹出一次 Windows 权限确认，翻译需要重新点“开始”。"),
                        ActionText = T("重新打开"), Action = () => RestartAsAdmin(remember: false) },
                new() { Glyph = "\uE713", GlyphBrush = Res("B.Text2"), Title = T("以后每次都以管理员身份打开"), Detail = T("可以在“设置”里随时关掉。"),
                        ActionText = T("总是这样"), Action = () => RestartAsAdmin(remember: true) },
            }, preflight: false);
    }

    private void RestartAsAdmin(bool remember)
    {
        if (remember) { _cfg.General.RunAsAdmin = true; RunAsAdminCheck.IsChecked = true; }
        _cfg.Save();
        if (!Elevation.RelaunchElevated()) { Toast(T("没有获得管理员权限，继续以普通权限运行")); return; }
        ExitApp();
    }

    private void RunAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        _cfg.General.RunAsAdmin = RunAsAdminCheck.IsChecked == true;
        _cfg.Save();
        if (_cfg.General.RunAsAdmin && !Elevation.IsElevated)
            ShowNotice("warn", T("下次打开时以管理员身份运行"), T("现在就重新打开吗？"),
                new() { new() { Glyph = "\uE7EF", GlyphBrush = Res("B.Warn"), Title = T("以管理员身份重新打开"), Detail = T("会弹出一次 Windows 权限确认，翻译需要重新点“开始”。"),
                                ActionText = T("重新打开"), Action = () => RestartAsAdmin(remember: true) } }, preflight: false);
    }
}
