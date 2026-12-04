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

internal static class TestTerms
{
    /// <summary>内置 COD 术语包（含通用射击游戏基础包），不带任何“我的术语”。</summary>
    internal static GVT.Core.Config.Glossary Cod()
        => new GVT.Core.Config.TermStore(Path.Combine(Path.GetTempPath(), "gvt-tests-no-such-dir")).Build("cod", "");
}
