using GVT.Core.Pipeline;

namespace GVT.Core.Maintenance;

/// <summary>
/// 日志目录（logs\：运行日志、延迟表、翻译记录、识别录音）按总大小清理：超过上限时从最旧的文件删起，删到上限的 90%。
/// 本次运行正在写的文件、最近 10 分钟内改过的文件不删。反馈（feedback\）不在 logs 下，不受影响。
/// </summary>
public static class LogJanitor
{
    public sealed record Result(long BytesBefore, long BytesAfter, int FilesDeleted);

    public static long SizeOf(string dir)
        => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => SafeLength(f)) : 0;

    /// <param name="maxBytes">上限；≤ 0 表示不限，不清理。</param>
    /// <param name="protect">不能删的文件（完整路径）。</param>
    public static Result Clean(string dir, long maxBytes, IEnumerable<string?>? protect = null, DateTime? now = null)
    {
        if (!Directory.Exists(dir)) return new Result(0, 0, 0);
        var files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        long total = files.Sum(SafeLength);
        if (maxBytes <= 0 || total <= maxBytes) return new Result(total, total, 0);

        long before = total;
        var keep = new HashSet<string>((protect ?? []).Where(p => !string.IsNullOrEmpty(p)).Select(p => Path.GetFullPath(p!)), StringComparer.OrdinalIgnoreCase);
        var recent = (now ?? DateTime.Now).AddMinutes(-10);
        long target = (long)(maxBytes * 0.9);
        int deleted = 0;
        foreach (var f in files.OrderBy(f => f.LastWriteTime))
        {
            if (total <= target) break;
            if (keep.Contains(f.FullName) || f.LastWriteTime > recent) continue;
            long len = SafeLength(f);
            try
            {
                f.Delete();
                total -= len;
                deleted++;
            }
            catch { /* 正在被占用：跳过 */ }
        }
        // 删空的子目录（utterances 之类）留着无妨，不处理
        if (deleted > 0) Log.Info($"日志清理：删除 {deleted} 个旧文件，日志目录 {Mb(total)} MB（上限 {Mb(maxBytes)} MB）");
        return new Result(before, total, deleted);
    }

    public static double Mb(long bytes) => Math.Round(bytes / 1024.0 / 1024.0, 1);

    private static long SafeLength(FileInfo f)
    {
        try { return f.Exists ? f.Length : 0; } catch { return 0; }
    }
}
