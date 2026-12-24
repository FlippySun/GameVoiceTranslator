using System.IO;
using System.Threading;
using System.Windows;
using GVT.Core.Config;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

public partial class App : Application
{
    private const string InstanceMutexName = "GVT_GameVoiceTranslator_SingleInstance";
    public const string ShowEventName = "GVT_GameVoiceTranslator_ShowMainWindow";
    private Mutex? _instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 以管理员身份运行的“安装虚拟声卡”助手：只装驱动，不开界面
        var hi = Array.IndexOf(e.Args, DriverInstaller.HelperArg);
        if (hi >= 0)
        {
            Shutdown(DriverInstaller.RunHelper(e.Args));
            return;
        }

        // 以管理员身份重新打开的：等旧的那个退出
        GVT.App.Services.Elevation.WaitForPreviousInstance(e.Args);

        // 只允许运行一个：再次打开时把已经在运行（可能缩在托盘里）的窗口叫出来
        bool debugShot = e.Args.Contains("--shot");
        // 截图会切语言、改设置：没指定配置目录就用临时的，不动用户自己的设置
        if (debugShot && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GVT_CONFIG_DIR")))
            Environment.SetEnvironmentVariable("GVT_CONFIG_DIR", Path.Combine(Path.GetTempPath(), "GVT-shot-" + Environment.ProcessId));
        if (!debugShot)
        {
            _instanceMutex = new Mutex(true, InstanceMutexName, out bool first);
            if (!first)
            {
                try { using var show = EventWaitHandle.OpenExisting(ShowEventName); show.Set(); } catch { }
                Shutdown();
                return;
            }
        }

        // 截图检查时把界面绑定错误记到输出目录：绑错名字编译不会报错，只会悄悄不显示
        var shot = Array.IndexOf(e.Args, "--shot");
        if (shot >= 0 && shot + 1 < e.Args.Length)
        {
            Directory.CreateDirectory(e.Args[shot + 1]);
            System.Diagnostics.PresentationTraceSources.Refresh();
            var bindings = System.Diagnostics.PresentationTraceSources.DataBindingSource;
            bindings.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(Path.Combine(e.Args[shot + 1], "binding-errors.txt")));
            bindings.Switch.Level = System.Diagnostics.SourceLevels.Warning;
            System.Diagnostics.Trace.AutoFlush = true;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("未处理异常：" + ex.Exception);
            MessageBox.Show(ex.Exception.Message, T("出错了"));
            ex.Handled = true;
        };

        // 如果上次崩溃后守护进程还在转发原声，现在由主程序接管
        try
        {
            using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, "GVT_Watchdog_StopPassthrough");
            stop.Set();
        }
        catch { }

        AppConfig cfg;
        try { cfg = AppConfig.LoadOrCreate(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 打不开（被占用、没有权限、磁盘满）不等于坏了：不能拿默认设置覆盖，说清楚后退出
            Log.Error("设置文件打不开：" + ex);
            GVT.Core.Localization.Loc.Instance.SetLanguage(GVT.Core.Localization.Loc.SystemDefault());
            MessageBox.Show(T("无法打开设置文件：{0}\n\n文件可能被占用或磁盘已满。处理后重新打开即可，设置不会丢失。", ex.Message), T("出错了"));
            Shutdown();
            return;
        }

        // 设置了“以管理员身份运行”：重新以管理员身份打开（用户在权限确认框点“否”就照常以普通权限运行）
        if (cfg.General.RunAsAdmin && !GVT.App.Services.Elevation.IsElevated && !debugShot
            && !e.Args.Contains(GVT.App.Services.Elevation.AfterPidArg))
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
            _instanceMutex = null;
            if (GVT.App.Services.Elevation.RelaunchElevated()) { Shutdown(); return; }
            _instanceMutex = new Mutex(true, InstanceMutexName, out _);
        }
        // 界面语言：没选过就跟随系统语言，之后记住
        if (string.IsNullOrEmpty(cfg.General.Language)) { cfg.General.Language = GVT.Core.Localization.Loc.SystemDefault(); cfg.Save(); }
        // 截图调试用：--lang en 只影响这一次运行
        var li = Array.IndexOf(e.Args, "--lang");
        GVT.Core.Localization.Loc.Instance.SetLanguage(li >= 0 && li + 1 < e.Args.Length ? e.Args[li + 1] : cfg.General.Language);
        VoiceCatalog.LoadCustom(cfg);
        // 术语：1.0.2 的单文件词库迁移成“我的术语”（只迁用户改过的词），然后按当前游戏包合并
        var terms = new TermStore(AppConfig.ConfigDirectory);
        if (terms.MigrateLegacy(cfg.ResolveGlossaryPath()) >= 0 && string.IsNullOrEmpty(cfg.Terms.TeammateNote))
        {
            cfg.Terms.TeammateNote = TermStore.MigratedTeammateNote;
            cfg.Save();
        }
        terms.Activate(cfg.Terms.ActivePack, cfg.Terms.TeammateNote);

        Log.Info($"配置目录：{AppConfig.ConfigDirectory}");
        UiCulture.Follow();
        var window = new MainWindow(cfg, terms);
        if (!debugShot) window.ListenForShowRequests(ShowEventName);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
