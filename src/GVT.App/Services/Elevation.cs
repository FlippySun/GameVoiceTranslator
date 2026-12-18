using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GVT.App.Services;

/// <summary>
/// 管理员权限：Windows 不会把管理员权限窗口（很多游戏和反作弊会以管理员身份运行）里的键盘、鼠标输入
/// 交给普通权限的程序，所以游戏以管理员身份运行时，翻译软件也要以管理员身份运行，快捷键才收得到。
/// </summary>
public static class Elevation
{
    /// <summary>重新以管理员身份打开时带上旧进程的 id：新进程等旧进程退出后再启动（避免“只允许运行一个”把新的挡掉）。</summary>
    public const string AfterPidArg = "--after-pid";

    private const int SECURITY_MANDATORY_HIGH_RID = 0x3000;

    /// <summary>进程的完整性级别（Medium = 0x2000，High = 0x3000）；读不到返回 null。</summary>
    public static int? IntegrityLevel(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out var token)) return null;
            try
            {
                GetTokenInformation(token, 25 /* TokenIntegrityLevel */, IntPtr.Zero, 0, out int len);
                if (len <= 0) return null;
                var buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (!GetTokenInformation(token, 25, buf, len, out _)) return null;
                    var sid = Marshal.ReadIntPtr(buf);
                    int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(h); }
    }

    private static readonly Lazy<int> CurrentLevel = new(() => IntegrityLevel(Environment.ProcessId) ?? 0x2000);

    public static bool IsElevated => CurrentLevel.Value >= SECURITY_MANDATORY_HIGH_RID;

    /// <summary>前台窗口所属的进程比我们权限高（我们收不到它里面的按键）。返回那个进程名；没有这种情况返回 null。</summary>
    public static string? HigherForegroundProcess()
    {
        if (IsElevated) return null;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var level = IntegrityLevel((int)pid);
        if (level is not { } l || l <= CurrentLevel.Value) return null;
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return "?"; }
    }

    /// <summary>以管理员身份重新打开自己（会弹 Windows 权限确认）。用户点了“否”返回 false。</summary>
    public static bool RelaunchElevated(IEnumerable<string>? extraArgs = null)
    {
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
        var args = new[] { AfterPidArg, Environment.ProcessId.ToString() }.Concat(extraArgs ?? Array.Empty<string>());
        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)),
                WorkingDirectory = AppContext.BaseDirectory,
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // 用户在权限确认框点了“否”
    }

    /// <summary>如果命令行带了 --after-pid，等那个进程退出（最多 15 秒）。</summary>
    public static void WaitForPreviousInstance(string[] args)
    {
        var i = Array.IndexOf(args, AfterPidArg);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(15000); }
        catch (ArgumentException) { } // 已经退出了
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int returned);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
