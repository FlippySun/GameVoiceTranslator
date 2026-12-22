namespace GVT.Core.Pipeline;

/// <summary>
/// 设备停止工作（拔掉、休眠、在系统里改了格式）后等原来那个设备回来，回来就重新打开。绝不改用别的设备。
/// 改格式之类的情况设备其实一直都在，所以先很快试一次，接上了就不惊动用户；没接上才报告断开，之后每 2 秒看一次。
/// </summary>
public sealed class DeviceRecovery : IDisposable
{
    public sealed class Slot
    {
        public required string Name { get; init; }
        public required bool IsSend { get; init; }
        /// <summary>重新打开。设备还没回来返回 false；回来了但打不开就抛异常（下次再试）。</summary>
        public required Func<bool> Reopen { get; init; }
        public bool Down { get; internal set; }
        internal bool Announced;
        internal string? LastError;
        /// <summary>重新打开的同时又停了：这次不算接上。</summary>
        internal bool LostAgain;
    }

    private readonly object _lock = new();
    private readonly List<Slot> _slots = new();
    private readonly Timer? _timer;
    private int _ticking;
    private volatile bool _disposed;

    public const int FirstTryMs = 300, RetryMs = 2000;

    /// <param name="useTimer">测试时关掉，手动调用 Tick。</param>
    public DeviceRecovery(bool useTimer = true) => _timer = useTimer ? new Timer(_ => Tick()) : null;

    /// <summary>很快试过一次仍然没接上：告诉用户断开了。</summary>
    public event Action<Slot>? Lost;
    /// <summary>接回来了（Announced = 之前告诉过用户断开）。</summary>
    public event Action<Slot, bool>? Recovered;
    /// <summary>某个方向能不能用变了。</summary>
    public event Action? StateChanged;

    public Slot Add(string name, bool isSend, Func<bool> reopen)
    {
        var s = new Slot { Name = name, IsSend = isSend, Reopen = reopen };
        lock (_lock) _slots.Add(s);
        return s;
    }

    public bool IsDown(bool isSend) { lock (_lock) return _slots.Any(s => s.IsSend == isSend && s.Down); }

    /// <summary>设备停止工作了（可以在音频线程上调用）。</summary>
    public void MarkLost(Slot slot)
    {
        lock (_lock)
        {
            slot.LostAgain = true;
            if (_disposed || slot.Down) return;
            slot.Down = true;
            slot.LastError = null;
        }
        StateChanged?.Invoke();
        _timer?.Change(FirstTryMs, RetryMs);
    }

    public void Tick()
    {
        // 打开设备可能比间隔还慢：上一轮没完就跳过
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            List<Slot> down;
            lock (_lock)
            {
                if (_disposed) return;
                down = _slots.Where(s => s.Down).ToList();
            }
            foreach (var s in down)
            {
                bool ok = false;
                lock (_lock) s.LostAgain = false;
                try { ok = s.Reopen(); }
                catch (Exception ex)
                {
                    if (s.LastError != ex.Message) Log.Warn($"{s.Name}还不能重新打开，稍后再试：{ex.Message}");
                    s.LastError = ex.Message;
                }
                if (_disposed) return;
                lock (_lock) if (s.LostAgain) ok = false;
                if (!ok)
                {
                    if (!s.Announced) { s.Announced = true; Lost?.Invoke(s); }
                    continue;
                }
                bool announced = s.Announced;
                lock (_lock) { s.Down = false; s.Announced = false; }
                StateChanged?.Invoke();
                Recovered?.Invoke(s, announced);
            }
            lock (_lock)
                if (!_disposed && _slots.All(s => !s.Down)) _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        _timer?.Dispose();
    }
}
