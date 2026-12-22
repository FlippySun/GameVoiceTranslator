using GVT.Core.Aliyun;

namespace GVT.Core.Pipeline;

/// <summary>
/// 盯着和百炼的连接。某句因为连不上或超时失败时马上另外试一次：确实不通才算断网，之后每隔几秒试一次，通了就恢复；
/// 试得通说明只是那一句慢，不打扰用户。Key 无效、欠费这类不会自己好的单独记（按来源记：发送和接收用的模型可能不一样）。
/// </summary>
public sealed class ConnectionMonitor : IDisposable
{
    private readonly Func<CancellationToken, Task<FailureKind>> _probe;
    private readonly TimeSpan _retry;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, FailureKind> _blocked = new();
    private bool _offline, _checking;

    /// <param name="probe">试一次连接：通了返回 None。</param>
    public ConnectionMonitor(Func<CancellationToken, Task<FailureKind>> probe, TimeSpan? retry = null)
    {
        _probe = probe;
        _retry = retry ?? TimeSpan.FromSeconds(5);
    }

    public bool Offline { get { lock (_lock) return _offline; } }
    /// <summary>要用户去处理的问题（没有为 None）。</summary>
    public FailureKind Blocked { get { lock (_lock) return _blocked.Values.FirstOrDefault(); } }

    /// <summary>Offline 或 Blocked 变了（在任意线程触发）。</summary>
    public event Action? Changed;

    /// <summary>一句话失败了。返回归类后的原因。</summary>
    public FailureKind Report(string source, Exception ex)
    {
        var kind = ServiceFailure.Classify(ex);
        if (ServiceFailure.NeedsUser(kind)) SetBlocked(source, kind);
        else if (kind is FailureKind.Network or FailureKind.Timeout) Check();
        return kind;
    }

    /// <summary>一句话完整成功了：这个来源之前的 Key / 欠费问题已经解决。</summary>
    public void ReportOk(string source) => SetBlocked(source, FailureKind.None);

    private void SetBlocked(string source, FailureKind kind)
    {
        lock (_lock)
        {
            var before = _blocked.Values.FirstOrDefault();
            if (kind == FailureKind.None) _blocked.Remove(source); else _blocked[source] = kind;
            if (_blocked.Values.FirstOrDefault() == before) return;
        }
        Changed?.Invoke();
    }

    /// <summary>怀疑断网：开始试连接（已经在试就不重复）。</summary>
    public void Check()
    {
        lock (_lock)
        {
            if (_checking || _cts.IsCancellationRequested) return;
            _checking = true;
        }
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        try
        {
            while (true)
            {
                FailureKind r;
                try { r = await _probe(_cts.Token).ConfigureAwait(false); }
                catch (Exception ex) when (!_cts.IsCancellationRequested) { r = ServiceFailure.Classify(ex); }
                // 有回应就算通（哪怕是报错）：能不能用由每句话自己的结果判断
                bool down = r is FailureKind.Network or FailureKind.Timeout;
                bool changed;
                lock (_lock)
                {
                    if (_cts.IsCancellationRequested) return;
                    changed = _offline != down;
                    _offline = down;
                    if (!down) _checking = false;
                }
                if (changed) Changed?.Invoke();
                if (!down) return;
                await Task.Delay(_retry, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose() { try { _cts.Cancel(); } catch (ObjectDisposedException) { } }
}
