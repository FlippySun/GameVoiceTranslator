using GVT.Core.Config;

namespace GVT.Tests;

public class PackAutoSwitchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-auto-" + Guid.NewGuid().ToString("N"));
    private readonly TermStore _store;
    private readonly PackAutoSwitch _auto = new();

    public PackAutoSwitchTests() { Directory.CreateDirectory(_dir); _store = new TermStore(_dir); _store.Activate("cod", ""); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string? See(string process)
    {
        var p = _auto.Observe(process, _store);
        if (p != null) _store.Activate(p.Id, "");
        return p?.Id;
    }

    private void ImportPack(string id, string? extends, params string[] processes)
    {
        var f = Path.Combine(_dir, id + ".src.json");
        File.WriteAllText(f, System.Text.Json.JsonSerializer.Serialize(new TermPack { Id = id, Name = id, Extends = extends, Processes = processes.Length == 0 ? null : processes.ToList(), Entries = { new GlossaryEntry { Zh = "测试", En = "test" } } }, AppConfig.JsonOptions));
        _store.Import(f);
    }

    [Fact]
    public void SwitchesPerGame_AndIgnoresOtherPrograms()
    {
        Assert.Null(See("chrome"));
        Assert.Equal("cs2", See("cs2.exe"));
        Assert.Null(See("WeChat"));
        Assert.Null(See("CS2"));
        Assert.Equal("valorant", See("valorant-win64-shipping"));
        Assert.Equal("cs2", See("cs2"));
        Assert.Null(See("?"));
        Assert.Null(See(""));
    }

    [Fact]
    public void ManualChoice_IsKeptUntilAnotherGame()
    {
        Assert.Equal("apex", See("r5apex"));
        _store.Activate("fps", "");
        Assert.Null(See("chrome"));
        Assert.Null(See("r5apex"));
        Assert.Null(See("r5apex_dx12")); // 同一个游戏的另一个进程
        Assert.Equal("fps", _store.Current.PackId);
        Assert.Equal("pubg", See("TslGame"));
        Assert.Equal("apex", See("r5apex"));
    }

    [Fact]
    public void Reset_SwitchesAgain()
    {
        Assert.Equal("cs2", See("cs2"));
        _store.Activate("fps", "");
        _auto.Reset();
        Assert.Equal("cs2", See("cs2"));
    }

    [Fact]
    public void UsersOwnPack_Wins()
    {
        ImportPack("my-cs2", "fps", "cs2");
        Assert.Equal("my-cs2", See("cs2"));
        // 正在用叠加在这个游戏内置包上的自己的包：不动
        ImportPack("my-val", "valorant");
        _store.Activate("my-val", "");
        Assert.Null(See("VALORANT-Win64-Shipping"));
    }

    [Fact]
    public void PackInstalledWhilePlaying_IsNoticed()
    {
        Assert.Null(See("Overwatch"));
        ImportPack("ow", "fps", "Overwatch.exe");
        Assert.Equal("ow", See("Overwatch"));
    }

    [Fact]
    public void BuiltInProcesses_AreUniqueAndClean()
    {
        var packs = TermStore.LoadBuiltInPacks();
        Assert.All(packs.Where(p => p.Id != "fps"), p => Assert.NotEmpty(p.Processes!));
        var all = packs.SelectMany(p => p.Processes ?? []).ToList();
        Assert.Equal(all.Count, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, x => Assert.False(x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ExportKeepsProcesses()
    {
        _store.Activate("apex", "");
        var f = Path.Combine(_dir, "out.json");
        _store.ExportMerged(f);
        Assert.Contains("r5apex_dx12", _store.Import(f).Processes!);
    }
}
