using System.Runtime.CompilerServices;

namespace GVT.Tests;

internal static class TestSetup
{
    /// <summary>测试的日志、配置写到临时目录，不混进本机正在用的软件的日志里。</summary>
    [ModuleInitializer]
    internal static void UseTempConfigDir()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GVT_CONFIG_DIR"))) return;
        var dir = Path.Combine(Path.GetTempPath(), "gvt-tests");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("GVT_CONFIG_DIR", dir);
    }
}
