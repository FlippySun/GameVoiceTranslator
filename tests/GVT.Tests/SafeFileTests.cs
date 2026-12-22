using GVT.Core.Config;
using GVT.Core.Soundboard;

namespace GVT.Tests;

/// <summary>设置等用户文件：写到一半不丢，坏了自动恢复。</summary>
public class SafeFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gvt-safe-").FullName;
    private string Cfg => Path.Combine(_dir, "config.json");
    public void Dispose() => Directory.Delete(_dir, true);

    private AppConfig SaveTwice()
    {
        var c = AppConfig.LoadOrCreate(Cfg);
        c.Send.MicDevice = "上一次";
        c.Save(Cfg);
        c.Send.MicDevice = "最新";
        c.Save(Cfg);
        return c;
    }

    private FileRecovery? Recovery() => SafeFile.TakeRecoveries().SingleOrDefault(r => r.Path == Cfg);

    [Theory]
    [InlineData("")]                      // 断电后变成空文件
    [InlineData("\0\0\0\0\0\0\0\0")]      // 断电后全是 0
    [InlineData("{ \"Send\": { \"MicDe")] // 只写了一半
    [InlineData("null")]
    public void DamagedConfig_IsRestoredFromBackup(string damaged)
    {
        SaveTwice();
        File.WriteAllText(Cfg, damaged);
        var c = AppConfig.LoadOrCreate(Cfg);
        Assert.Equal("上一次", c.Send.MicDevice);
        var r = Recovery();
        Assert.Equal(RecoveryKind.Backup, r?.Kind);
        Assert.Equal(damaged, File.ReadAllText(r!.DamagedCopy!));
        // 恢复后再打开是正常的，不会重复提示
        Assert.Equal("上一次", AppConfig.LoadOrCreate(Cfg).Send.MicDevice);
        Assert.Null(Recovery());
    }

    [Fact]
    public void BothDamaged_FallsBackToDefaults_AndSaysSo()
    {
        SaveTwice();
        File.WriteAllText(Cfg, "{");
        File.WriteAllText(Cfg + ".bak", "{");
        var c = AppConfig.LoadOrCreate(Cfg);
        Assert.Equal("", c.Send.MicDevice);
        Assert.Equal(AppConfig.CurrentSettingsRevision, c.SettingsRevision);
        Assert.Equal(RecoveryKind.Defaults, Recovery()?.Kind);
    }

    [Fact]
    public void OneBadValue_OnlyResetsThatValue()
    {
        var def = new AppConfig();
        File.WriteAllText(Cfg, $$"""{ "SettingsRevision": {{AppConfig.CurrentSettingsRevision}}, "Send": { "MicDevice": "我的麦", "HoldBeforeSendMs": "半秒", "Gate": "Nope" }, "CustomVoices": null }""");
        var c = AppConfig.LoadOrCreate(Cfg);
        Assert.Equal("我的麦", c.Send.MicDevice);
        Assert.Equal(def.Send.HoldBeforeSendMs, c.Send.HoldBeforeSendMs);
        Assert.Equal(def.Send.Gate, c.Send.Gate);
        Assert.NotNull(c.CustomVoices);
        Assert.Equal(RecoveryKind.Partial, Recovery()?.Kind);
    }

    [Fact]
    public void LockedConfig_IsNotTreatedAsDamaged()
    {
        SaveTwice();
        using (new FileStream(Cfg, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => AppConfig.LoadOrCreate(Cfg));
        Assert.Null(Recovery());
        Assert.Equal("最新", AppConfig.LoadOrCreate(Cfg).Send.MicDevice);
    }

    [Fact]
    public void DeletedConfig_StartsFresh_InsteadOfUsingBackup()
    {
        // 自己删掉 config.json 是“全部恢复默认”的办法，不能又从备份里变回来
        SaveTwice();
        File.Delete(Cfg);
        Assert.Equal("", AppConfig.LoadOrCreate(Cfg).Send.MicDevice);
        Assert.Null(Recovery());
    }

    [Fact]
    public void OnlyLastFewDamagedCopiesAreKept_AndNoTempFileIsLeft()
    {
        SaveTwice();
        for (int i = 0; i < 6; i++) { File.WriteAllText(Cfg, "{"); AppConfig.LoadOrCreate(Cfg); }
        SafeFile.TakeRecoveries();
        Assert.Equal(3, Directory.GetFiles(_dir, "config.json.bad-*").Length);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void MyTermsAndSoundboard_AreRestoredToo()
    {
        var terms = new TermStore(_dir);
        terms.UpsertMy(new GlossaryEntry { Zh = "铁卫", En = "Colossus" });
        terms.UpsertMy(new GlossaryEntry { Zh = "小王", En = "Wang" });
        File.WriteAllText(terms.MyTermsPath, "{ \"Entries\": [ {");
        var again = new TermStore(_dir);
        Assert.Contains(again.My.Entries, e => e.Zh == "铁卫");

        var index = Path.Combine(_dir, "soundboard", "soundboard.json");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.WriteAllText(index + ".bak", """{ "Clips": [ { "Name": "a", "File": "a.mp3" } ] }""");
        File.WriteAllText(index, "坏了");
        Assert.Single(new SoundboardStore(_dir).Clips);
        SafeFile.TakeRecoveries();
    }

    [Fact]
    public void KeyIsReplacedWithoutLeavingTheOldOne()
    {
        var p = Path.Combine(_dir, "k");
        SafeFile.WriteAllBytes(p, new byte[] { 1 }, backup: false);
        SafeFile.WriteAllBytes(p, new byte[] { 2 }, backup: false);
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(p));
        Assert.Single(Directory.GetFiles(_dir));
    }
}
