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
        if (Elevation.IsElevated) return;
        _elevationTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => CheckForegroundElevation(), Dispatcher);
        _elevationTimer.Start();
    }

    private void CheckForegroundElevation()
    {
        if (!_host.Running) return;
        var name = Elevation.HigherForegroundProcess();
        if (name == null || !_elevationWarned.Add(name)) return;
        Log.Warn($"前台程序 {name} 以管理员身份运行，翻译软件没有：游戏里按快捷键收不到");
        _tray?.ShowHint(T("游戏里按快捷键可能没反应"),
            T("{0} 以管理员身份运行。打开游戏双译可一键以管理员身份重启。", name));
        ShowNotice("warn", T("游戏里按快捷键可能没反应"),
            T("{0} 以管理员身份运行，按住说话键在游戏里无法生效。", name),
            new()
            {
                new() { Glyph = "\uE7EF", GlyphBrush = Res("B.Warn"), Title = T("以管理员身份重新打开"), Detail = T("将请求一次 Windows 授权，之后需重新开始翻译。"),
                        ActionText = T("重新打开"), Action = () => RestartAsAdmin(remember: false) },
                new() { Glyph = "\uE713", GlyphBrush = Res("B.Text2"), Title = T("以后每次都以管理员身份打开"), Detail = T("可以在“设置”里随时关掉。"),
                        ActionText = T("总是这样"), Action = () => RestartAsAdmin(remember: true) },
            }, preflight: false);
    }

    private void RestartAsAdmin(bool remember)
    {
        if (remember) { _cfg.General.RunAsAdmin = true; _settingsVm.Sync(); }
        _cfg.Save();
        if (!Elevation.RelaunchElevated()) { Toast(T("没有获得管理员权限，继续以普通权限运行")); return; }
        ExitApp();
    }

    /// <summary>在设置里打开了“以管理员身份运行”，而现在不是管理员：问要不要现在重开。</summary>
    private void OfferRestartAsAdmin()
        => ShowNotice("warn", T("下次打开时以管理员身份运行"), T("现在就重新打开吗？"),
                new() { new() { Glyph = "\uE7EF", GlyphBrush = Res("B.Warn"), Title = T("以管理员身份重新打开"), Detail = T("将请求一次 Windows 授权，之后需重新开始翻译。"),
                                ActionText = T("重新打开"), Action = () => RestartAsAdmin(remember: true) } }, preflight: false);
}
