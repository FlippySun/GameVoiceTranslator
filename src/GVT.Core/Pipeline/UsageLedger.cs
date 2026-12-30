using System.Globalization;
using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Config;

namespace GVT.Core.Pipeline;

/// <summary>某一段时间里花了多少钱（元），按用途分开。</summary>
public sealed class UsageAmount
{
    public double Asr { get; set; }
    public double Translate { get; set; }
    public double Speech { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public double Total => Asr + Translate + Speech;

    internal void Add(ServiceKind kind, double yuan)
    {
        if (kind == ServiceKind.Asr) Asr += yuan;
        else if (kind == ServiceKind.Translate) Translate += yuan;
        else Speech += yuan;
    }

    internal void Add(UsageAmount o) { Asr += o.Asr; Translate += o.Translate; Speech += o.Speech; }
}

/// <summary>
/// 花费累计：每天一条，存在配置目录的 usage.json。翻译、开始前检查、试听、重听的花费都算进来。
/// 有变化后最多 10 秒存一次，退出时再存一次。
/// </summary>
public sealed class UsageLedger : IDisposable
{
    private const int KeepDays = 400;
    private const int SaveDelayMs = 10_000;

    private sealed class FileData { public SortedDictionary<string, UsageAmount> Days { get; set; } = new(StringComparer.Ordinal); }

    private readonly object _lock = new();
    private readonly object _fileLock = new();
    private readonly string _path;
    private readonly BudgetConfig _budget;
    private readonly Func<DateTime> _now;
    private readonly SortedDictionary<string, UsageAmount> _days = new(StringComparer.Ordinal);
    private readonly Timer _timer;
    private bool _dirty, _disposed;

    public UsageLedger(string path, BudgetConfig budget, Func<DateTime>? now = null)
    {
        (_path, _budget, _now) = (path, budget, now ?? (() => DateTime.Now));
        try
        {
            foreach (var (day, amount) in SafeFile.ReadJson<FileData>(path, AppConfig.JsonOptions)?.Days ?? new())
                if (amount != null && DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) _days[day] = amount;
        }
        catch (Exception ex) { Log.Warn("读取花费记录失败，这次从零开始记：" + ex.Message); }
        _timer = new Timer(_ => Save());
    }

    public void Add(Charge c)
    {
        var yuan = Pricing.Cost(c, _budget);
        if (!(yuan > 0)) return;
        lock (_lock)
        {
            if (_disposed) return;
            var key = Key(_now());
            if (!_days.TryGetValue(key, out var d)) _days[key] = d = new UsageAmount();
            d.Add(c.Kind, yuan);
            if (_dirty) return;
            _dirty = true;
            _timer.Change(SaveDelayMs, Timeout.Infinite);
        }
    }

    public UsageAmount Today => Sum(Key(_now()));
    public UsageAmount ThisMonth => Sum(Key(_now())[..7]);

    /// <summary>最近 count 天每天的花费（没有记录的那天是 0），从早到晚。数据页画图用。</summary>
    public List<(DateTime Day, UsageAmount Amount)> RecentDays(int count)
    {
        var today = _now().Date;
        return Enumerable.Range(0, count).Select(i => today.AddDays(i - count + 1))
            .Select(d => (d, Sum(Key(d)))).ToList();
    }

    private UsageAmount Sum(string prefix)
    {
        var r = new UsageAmount();
        lock (_lock)
            foreach (var (day, amount) in _days)
                if (day.StartsWith(prefix, StringComparison.Ordinal)) r.Add(amount);
        return r;
    }

    private static string Key(DateTime t) => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Save()
    {
        lock (_fileLock)
        {
            string json;
            lock (_lock)
            {
                if (!_dirty) return;
                _dirty = false;
                var oldest = Key(_now().AddDays(-KeepDays));
                foreach (var k in _days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) _days.Remove(k);
                json = JsonSerializer.Serialize(new FileData { Days = _days }, AppConfig.JsonOptions);
            }
            try { SafeFile.WriteAllText(_path, json); }
            catch (Exception ex)
            {
                Log.Warn("保存花费记录失败，稍后再试：" + ex.Message);
                lock (_lock) { _dirty = true; if (!_disposed) _timer.Change(SaveDelayMs, Timeout.Infinite); }
            }
        }
    }

    public void Dispose()
    {
        Save();
        lock (_lock) _disposed = true;
        _timer.Dispose();
    }
}
