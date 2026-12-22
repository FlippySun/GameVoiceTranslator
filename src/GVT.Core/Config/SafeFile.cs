using System.Text;
using System.Text.Json;
using GVT.Core.Pipeline;

namespace GVT.Core.Config;

/// <summary>坏文件是怎么处理的：用备份恢复 / 只把写错的几项恢复默认 / 没有备份，全部恢复默认。</summary>
public enum RecoveryKind { Backup, Partial, Defaults }

public sealed record FileRecovery(string Path, RecoveryKind Kind, string? DamagedCopy);

/// <summary>
/// 用户数据文件（设置、我的术语、语音包列表、花费记录）的读写。
/// 写：先写临时文件并确认落盘，再整体替换，原来那份留作 .bak——写到一半断电或崩溃，最多丢这一次改动。
/// 读：内容坏了就把坏文件另存一份，改用 .bak；.bak 也不行才当作没有。
/// </summary>
public static class SafeFile
{
    public const string BackupSuffix = ".bak";
    private const int KeepDamaged = 3;
    private static readonly object Lock = new();
    private static readonly List<FileRecovery> Pending = new();

    /// <summary>取走还没告诉用户的恢复记录（界面启动后显示一次）。</summary>
    public static List<FileRecovery> TakeRecoveries()
    {
        lock (Lock) { var r = Pending.ToList(); Pending.Clear(); return r; }
    }

    public static void WriteAllText(string path, string text, bool backup = true)
        => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text), backup);

    /// <param name="backup">false = 不留 .bak（例如 API Key：换掉的旧 Key 不该继续留在硬盘上）。</param>
    public static void WriteAllBytes(string path, byte[] bytes, bool backup = true)
    {
        lock (Lock)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            Retry(() =>
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes);
                    fs.Flush(flushToDisk: true); // 没落盘就替换的话，断电后可能得到一个全是 0 的文件
                }
            });
            Retry(() =>
            {
                if (backup && File.Exists(path)) File.Copy(path, path + BackupSuffix, overwrite: true);
                File.Move(tmp, path, overwrite: true);
            });
        }
    }

    /// <summary>
    /// 读一个 JSON 文件。不存在返回 null；内容坏了用备份，备份也不行返回 null（两种情况都记进 TakeRecoveries）。
    /// 文件被占用、没有权限不算坏：重试几次还不行就抛出，不能当成坏文件拿默认值覆盖掉。
    /// </summary>
    /// <param name="salvage">可选：内容不完全合格时先试着补救（返回 null = 救不了，去用备份）。</param>
    public static T? ReadJson<T>(string path, JsonSerializerOptions options, Func<string, T?>? salvage = null) where T : class
    {
        lock (Lock)
        {
            if (!File.Exists(path)) return null;
            string text = "";
            Retry(() => text = File.ReadAllText(path));
            if (Parse(text) is { } ok) return ok;
            if (salvage?.Invoke(text) is { } saved) { Report(path, RecoveryKind.Partial, SetAside(path)); return saved; }

            var damaged = SetAside(path);
            T? restored = null;
            var bak = path + BackupSuffix;
            if (File.Exists(bak))
            {
                string bakText = "";
                Retry(() => bakText = File.ReadAllText(bak));
                restored = Parse(bakText) ?? salvage?.Invoke(bakText);
                // 主文件先补回来：备份留着不动，下次保存前都还有一份好的
                if (restored != null) Retry(() => File.Copy(bak, path, overwrite: true));
            }
            Report(path, restored != null ? RecoveryKind.Backup : RecoveryKind.Defaults, damaged);
            return restored;
        }

        T? Parse(string s)
        {
            try { return JsonSerializer.Deserialize<T>(s, options); }
            catch (JsonException) { return null; }
        }
    }

    private static void Report(string path, RecoveryKind kind, string? damaged)
    {
        Pending.Add(new FileRecovery(path, kind, damaged));
        Log.Warn($"{Path.GetFileName(path)} 内容损坏，" + kind switch
        {
            RecoveryKind.Backup => "已用备份恢复",
            RecoveryKind.Partial => "写错的几项已恢复默认，其余保留",
            _ => "没有可用的备份，已恢复默认",
        } + (damaged != null ? $"；坏文件另存为 {Path.GetFileName(damaged)}" : ""));
    }

    /// <summary>坏文件改名留着（想手动找回内容时用），只留最近几份。</summary>
    private static string? SetAside(string path)
    {
        try
        {
            var stem = $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            var to = stem;
            for (int i = 2; File.Exists(to); i++) to = $"{stem}-{i}";
            File.Move(path, to);
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path) + ".bad-*")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepDamaged))
                File.Delete(old);
            return to;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>杀毒软件、同步盘会短暂占用文件：隔一会儿再试。</summary>
    private static void Retry(Action action)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 5 && ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                Thread.Sleep(40 * (i + 1));
            }
        }
    }
}
