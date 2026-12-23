using System.IO.Compression;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.Tests;

public class PlayerNamesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-names-" + Guid.NewGuid().ToString("N"));
    private readonly TermStore _store;

    public PlayerNamesTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new TermStore(_dir);
        _store.Activate("cod", "");
        _store.SetPlayers(
        [
            PlayerNames.Create("NightOwl", [], ["Owl"], me: true),
            PlayerNames.Create("Wang_Iron", ["老王", "王哥"], [], me: false),
        ]);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void NamesStayAsTheyAre_AndHelpChineseRecognition()
    {
        var g = _store.Current;
        Assert.Contains(("NightOwl", "NightOwl"), g.TermsFor(Direction.EnToZh));
        Assert.Contains(("Owl", "NightOwl"), g.TermsFor(Direction.EnToZh));
        Assert.Contains(("老王", "Wang_Iron"), g.TermsFor(Direction.ZhToEn));
        var hot = g.HotwordsFor(Direction.ZhToEn);
        Assert.True(hot.ContainsKey("老王"));
        Assert.True(hot.ContainsKey("Wang_Iron"));
        // 队友那一路的识别不带名单
        Assert.DoesNotContain("NightOwl", g.AsrScenePromptFor(Direction.EnToZh));
        Assert.DoesNotContain("Wang_Iron", g.AsrContextFor(Direction.EnToZh, 100000));
    }

    [Fact]
    public void MyNameTriggersTheAlert_TeammatesNamesDoNot()
    {
        var mine = PlayerNames.Mine(_store.Current.Entries);
        Assert.True(AddressedToMe.Check("Owl, behind you.", mine));
        Assert.False(AddressedToMe.Check("Wang Iron is down.", mine));
    }

    [Fact]
    public void SavingAgainReplacesTheList()
    {
        _store.SetPlayers([PlayerNames.Create("Bluebird77", [], [], me: false)]);
        var people = new TermStore(_dir).My.Entries.Where(PlayerNames.IsPerson).ToList();
        Assert.Equal("Bluebird77", Assert.Single(people).En);
    }

    [Fact]
    public void NamesNeverLeaveThePC()
    {
        _store.UpsertMy(new GlossaryEntry { Zh = "铁卫兵", En = "Ironguard", Category = "敌人" });
        Assert.DoesNotContain(TermSuggestions.Collect(_store), s => s.En is "NightOwl" or "Wang_Iron");
        Assert.Contains(TermSuggestions.Collect(_store), s => s.En == "Ironguard");

        var exported = Path.Combine(_dir, "pack.json");
        _store.ExportMerged(exported);
        var pack = File.ReadAllText(exported);
        Assert.Contains("Ironguard", pack);
        Assert.DoesNotContain("NightOwl", pack);
        Assert.DoesNotContain("Wang_Iron", pack);

        var zip = Path.Combine(_dir, "feedback.zip");
        new FeedbackStore(_dir).ExportPackage(zip, includeAudio: false, _dir, "1.0.8");
        using var archive = ZipFile.OpenRead(zip);
        using var reader = new StreamReader(archive.GetEntry("my-terms.json")!.Open());
        var mine = reader.ReadToEnd();
        Assert.Contains("Ironguard", mine);
        Assert.DoesNotContain("NightOwl", mine);
        Assert.DoesNotContain("Wang_Iron", mine);
    }
}
