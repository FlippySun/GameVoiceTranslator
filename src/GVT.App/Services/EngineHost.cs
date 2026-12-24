using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Localization;
using GVT.Core.Pipeline;

namespace GVT.App.Services;

/// <summary>
/// 一次翻译的生命周期：引擎、崩溃守护进程、本局记录。页面只通过它操作正在运行的翻译。
/// 引擎事件从后台线程来，这里统一切回界面线程再发出去。
/// </summary>
public sealed class EngineHost
{
    private readonly AppConfig _cfg;
    private readonly Dispatcher _ui;
    private Process? _watchdog;
    private EventWaitHandle? _watchdogGraceful;

    public EngineHost(AppConfig cfg, Dispatcher ui)
    {
        _cfg = cfg;
        _ui = ui;
    }

    public Engine? Engine { get; private set; }
    public bool Running => Engine != null;
    public SessionRecords Sessions { get; } = new();

    public event Action<SubtitleEvent>? Subtitle;
    public event Action<LatencyRecord>? Latency;
    /// <summary>某一句的录音（方向、句子号、声音、采样率）。</summary>
    public event Action<string, long, float[], int>? UtteranceAudio;

    /// <summary>开始一局。失败时抛出异常，引擎已经释放。</summary>
    public void Start(string apiKey, Glossary glossary)
    {
        if (Engine != null) return;
        Engine? engine = null;
        try
        {
            var services = new DashScopeServices(_cfg.DashScope, apiKey, glossary);
            engine = new Engine(_cfg, services, glossary, AppContext.BaseDirectory);
            engine.Subtitle += ev => _ui.BeginInvoke(() => Subtitle?.Invoke(ev));
            engine.Latency += r => _ui.BeginInvoke(() => Latency?.Invoke(r));
            var rate = engine.TtsSampleRate;
            engine.UtteranceAudio += (ch, id, audio) => _ui.BeginInvoke(() => UtteranceAudio?.Invoke(ch, id, audio, rate));
            engine.Start();
        }
        catch
        {
            engine?.Dispose();
            throw;
        }
        Engine = engine;
        StartWatchdog();
    }

    /// <summary>停止翻译，返回这一局的结果（没有在翻译时返回 null）。</summary>
    public EndedSession? Stop(Func<string, int> flaggedCount)
    {
        var ended = Engine == null ? null : Sessions.End(Engine, flaggedCount);
        Release();
        return ended;
    }

    /// <summary>退出时：只释放引擎和守护进程。</summary>
    public void Release()
    {
        Engine?.Dispose();
        Engine = null;
        StopWatchdog();
    }

    private void StartWatchdog()
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "GVT.Watchdog.exe");
            if (!File.Exists(exe)) { Log.Warn("未找到 GVT.Watchdog.exe，崩溃时无法自动恢复原声。"); return; }
            var pid = Environment.ProcessId;
            _watchdogGraceful = new EventWaitHandle(false, EventResetMode.ManualReset, $"GVT_Watchdog_Graceful_{pid}");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--parent"); psi.ArgumentList.Add(pid.ToString());
            psi.ArgumentList.Add("--capture"); psi.ArgumentList.Add(_cfg.Receive.SourceDevice);
            psi.ArgumentList.Add("--render"); psi.ArgumentList.Add(_cfg.Receive.HeadphoneDevice);
            psi.ArgumentList.Add("--lang"); psi.ArgumentList.Add(Loc.Instance.Language);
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
}
