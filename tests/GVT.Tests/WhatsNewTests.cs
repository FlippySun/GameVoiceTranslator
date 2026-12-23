using GVT.App.Services;
using GVT.App.ViewModels;
using GVT.Core.Config;
using GVT.Core.Maintenance;

namespace GVT.Tests;

/// <summary>更新后第一次打开的“新功能”：老用户看一次，新装的不看。</summary>
public class WhatsNewTests
{
    private sealed class Shell : IShell
    {
        public void Toast(string text) { }
        public System.Windows.Window Owner => null!;
        public bool EngineRunning => false;
        public void Navigate(string page) { }
    }

    private static readonly Version V109 = new(1, 0, 9);

    private static (WhatsNewViewModel Vm, AppConfig Config) Create(string seen)
    {
        var cfg = new AppConfig();
        cfg.Update.SeenVersion = seen;
        var services = new AppServices(cfg, new TermStore(AppConfig.ConfigDirectory), new Shell(), debounceSave: false);
        return (new WhatsNewViewModel(services, V109), cfg);
    }

    [Theory]
    [InlineData("", true)]        // 1.0.8 及以前没有这项记录
    [InlineData("1.0.8", true)]
    [InlineData("1.0.9", false)]  // 看过了
    [InlineData("1.1.0", false)]  // 装回旧版
    public void Shows_only_what_is_newer_than_last_seen(string seen, bool expected)
        => Assert.Equal(expected, WhatsNew.Since(seen, V109).Count > 0);

    [Fact]
    public void Nothing_is_announced_before_its_version() => Assert.Empty(WhatsNew.Since("", new Version(1, 0, 8)));

    [Fact]
    public void Old_config_sees_it_once()
    {
        var (vm, cfg) = Create("");
        vm.ShowIfUpdated();
        Assert.True(vm.IsOpen);
        Assert.NotEmpty(vm.Items);
        Assert.Equal("版本 1.0.9", vm.VersionText);
        Assert.Equal("", cfg.Update.SeenVersion); // 还没点“知道了”：下次打开继续显示

        vm.CloseCommand.Execute(null);
        Assert.False(vm.IsOpen);
        Assert.Equal("1.0.9", cfg.Update.SeenVersion);

        vm.ShowIfUpdated();
        Assert.False(vm.IsOpen);

        vm.ShowLatest(); // 设置页里还能再看
        Assert.True(vm.IsOpen);
    }

    [Fact]
    public void New_install_is_marked_as_already_seen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvt-config-{Guid.NewGuid():N}.json");
        try
        {
            var created = AppConfig.LoadOrCreate(path);
            Assert.Equal(UpdateChecker.CurrentVersion.ToString(3), created.Update.SeenVersion);
        }
        finally { File.Delete(path); }
    }
}
