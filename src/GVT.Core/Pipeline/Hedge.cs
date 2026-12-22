using System.Runtime.ExceptionServices;

namespace GVT.Core.Pipeline;

/// <summary>
/// 备用请求：主请求迟迟不回（网络抖动、服务端偶发卡住）时，不干等超时，再并行发一份备用请求，谁先成功用谁，另一份取消。
/// 主请求直接失败时立刻改用备用请求（等于重试一次）。
/// 云端调用的耗时大多很稳定，只有偶尔一次会卡好几秒，这样能把这种“长尾”压到“等待阈值 + 一次正常耗时”。
/// </summary>
public static class Hedge
{
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> primary,
        Func<CancellationToken, Task<T>> backup,
        TimeSpan after,
        CancellationToken ct,
        Action<string>? onBackup = null)
    {
        var cts1 = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var t1 = Start(primary, cts1.Token);
        if (after <= TimeSpan.Zero) after = Timeout.InfiniteTimeSpan; // 不并行发备用，只在主请求失败时重试
        try { await t1.WaitAsync(after, ct).ConfigureAwait(false); }
        catch (TimeoutException) { }
        catch { /* 主请求失败：下面改用备用 */ }
        ct.ThrowIfCancellationRequested();
        if (t1.IsCompletedSuccessfully) return t1.Result;

        onBackup?.Invoke(t1.IsCompleted ? "主请求失败：" + (t1.Exception?.InnerException?.Message ?? "已取消") : $"主请求 {after.TotalMilliseconds:F0} ms 未返回");
        var cts2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var t2 = Start(backup, cts2.Token);
        var pending = new List<Task<T>> { t2 };
        if (!t1.IsCompleted) pending.Add(t1);
        else Observe(t1);

        Exception? last = t1.IsFaulted ? t1.Exception!.InnerException : null;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            if (done.IsCompletedSuccessfully)
            {
                foreach (var p in pending) Observe(p);
                (done == t1 ? cts2 : cts1).Cancel();
                return done.Result;
            }
            // 备用请求先失败时还能等主请求；两个都失败才算失败
            // 有明确原因（如欠费）的错误不让后来的“超时”盖掉
            if (done.IsFaulted) last = last is null or TimeoutException or OperationCanceledException || done.Exception!.InnerException is not TimeoutException ? done.Exception!.InnerException : last;
            else last ??= new OperationCanceledException(ct);
        }
        ct.ThrowIfCancellationRequested();
        ExceptionDispatchInfo.Throw(last!);
        throw last!;
    }

    private static Task<T> Start<T>(Func<CancellationToken, Task<T>> f, CancellationToken ct)
    {
        try { return f(ct); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }

    private static void Observe(Task t) => t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
}
