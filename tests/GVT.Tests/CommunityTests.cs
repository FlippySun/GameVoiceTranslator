using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GVT.Core.Config;
using GVT.Core.Feedback;

namespace GVT.Tests;

/// <summary>1.0.5 社区术语包索引、玩家术语建议。</summary>
public class CommunityTests
{
    private sealed class FakeHttp(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request.RequestUri!.ToString()));
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    private static HttpResponseMessage Fail() => new(HttpStatusCode.ServiceUnavailable);

    private static byte[] PackBytes(string id = "ow", string version = "2026.12.17")
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new TermPack
        {
            Id = id, Name = "OW", Version = version, Extends = "fps",
            Entries = [new GlossaryEntry { En = "payload", Zh = "车" }],
        }, AppConfig.JsonOptions));

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    [Fact]
    public async Task FallsBackToMirror_AndRemembersIt()
    {
        var pack = PackBytes();
        var index = new PackIndex { Packs = [new PackIndexEntry { Id = "ow", File = "ow.json", Sha256 = Sha(pack), Version = "2026.12.17" }] };
        var http = new FakeHttp(url => url.StartsWith("https://a/") ? Fail()
            : url.EndsWith("index.json") ? Ok(JsonSerializer.SerializeToUtf8Bytes(index, AppConfig.JsonOptions)) : Ok(pack));
        var cat = new PackCatalog(new HttpClient(http), ["https://a/", "https://b/"]);

        var got = await cat.FetchIndexAsync();
        Assert.Single(got.Packs);
        var path = await cat.DownloadAsync(got.Packs[0]);
        Assert.Equal(pack, File.ReadAllBytes(path));
        // 第二次直接用上次成功的镜像
        Assert.Equal(new[] { "https://a/index.json", "https://b/index.json", "https://b/ow.json" }, http.Requests);
    }

    [Fact]
    public async Task Download_RejectsWrongChecksum()
    {
        var pack = PackBytes();
        var cat = new PackCatalog(new HttpClient(new FakeHttp(_ => Ok(pack))), ["https://a/"]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            cat.DownloadAsync(new PackIndexEntry { Id = "ow", File = "ow.json", Sha256 = new string('0', 64) }));
    }

    [Fact]
    public async Task Download_RejectsPackWhoseIdDoesNotMatchIndex()
    {
        var pack = PackBytes("other");
        var cat = new PackCatalog(new HttpClient(new FakeHttp(_ => Ok(pack))), ["https://a/"]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            cat.DownloadAsync(new PackIndexEntry { Id = "ow", File = "ow.json", Sha256 = Sha(pack) }));
    }

    [Fact]
    public async Task AllSourcesDown_ThrowsFriendlyError()
    {
        var cat = new PackCatalog(new HttpClient(new FakeHttp(_ => Fail())), ["https://a/", "https://b/"]);
        await Assert.ThrowsAsync<HttpRequestException>(() => cat.FetchIndexAsync());
    }

    [Fact]
    public void ParseIndex_DropsUnsafeEntries()
    {
        var json = """{"Schema":1,"Packs":[{"Id":"ok","File":"ok.json"},{"Id":"bad","File":"../x.json"},{"Id":"","File":"y.json"}]}""";
        var index = PackCatalog.ParseIndex(Encoding.UTF8.GetBytes(json));
        Assert.Equal(new[] { "ok" }, index.Packs.Select(p => p.Id));
    }

    [Theory]
    [InlineData("2026.12.17", "2026.12.9", 1)]
    [InlineData("2026.12.17", "2026.12.17", 0)]
    [InlineData("1.2", "1.10", -1)]
    [InlineData("v2", "1.9.9", 1)]
    [InlineData("2026.1.1", "", 1)]
    public void CompareVersions_IsNumericPerSegment(string a, string b, int expected) => Assert.Equal(expected, PackCatalog.CompareVersions(a, b));

    [Fact]
    public void StateOf_UsesImportedPackVersion()
    {
        var entry = new PackIndexEntry { Id = "ow", Version = "2026.12.17" };
        Assert.Equal(PackInstallState.NotInstalled, PackCatalog.StateOf(entry, []));
        Assert.Equal(PackInstallState.Installed, PackCatalog.StateOf(entry, [new TermPack { Id = "ow", Version = "2026.12.17" }]));
        Assert.Equal(PackInstallState.UpdateAvailable, PackCatalog.StateOf(entry, [new TermPack { Id = "ow", Version = "2026.11.01" }]));
        // 同名的内置包不算装了社区包
        Assert.Equal(PackInstallState.NotInstalled, PackCatalog.StateOf(entry, [new TermPack { Id = "ow", Version = "1", BuiltIn = true }]));
    }

    private static string RepoRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        return root!;
    }

    [Fact]
    public void RepoCommunityPacks_MatchIndexAndDoNotClashWithBuiltIns()
    {
        var dir = Path.Combine(RepoRoot(), "community", "packs");
        var index = PackCatalog.ParseIndex(File.ReadAllBytes(Path.Combine(dir, "index.json")));
        var rebuilt = PackCatalog.BuildIndex(dir, index);
        // 索引要和文件一致：改了包没重新生成索引时提醒（运行 GVT.Replay pack-index）
        Assert.Equal(rebuilt.Packs.Select(p => (p.Id, p.File, p.Sha256, p.Version, p.Entries)), index.Packs.Select(p => (p.Id, p.File, p.Sha256, p.Version, p.Entries)));
        var builtIn = TermStore.LoadBuiltInPacks().Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in index.Packs)
        {
            Assert.DoesNotContain(p.Id, builtIn);
            Assert.Matches("^[a-z0-9-]+$", p.Id);
            Assert.True(p.Entries > 0);
            if (p.Extends != null) Assert.Contains(p.Extends, builtIn);
        }
    }

    // ---------- 玩家术语建议 ----------

    private static TermStore StoreWith(params GlossaryEntry[] mine)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gvt-sugg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var store = new TermStore(dir);
        store.Activate("cod", "");
        store.My.Entries.AddRange(mine);
        return store;
    }

    [Fact]
    public void Collect_FindsAddsChangesAndRemovals_AndMarksConversationFixes()
    {
        var builtIn = TermStore.LoadBuiltInPacks().First(p => p.Id == "fps").Entries.First(e => e.En == "chopper");
        var store = StoreWith(
            new GlossaryEntry { En = "zorp drop", Zh = "佐普空投", Note = TermSuggestions.ConversationNote },
            new GlossaryEntry { En = builtIn.En, Zh = "直升机呀", Pack = "cod" },
            new GlossaryEntry { En = "gas", Zh = builtIn.Zh, Disabled = true },
            new GlossaryEntry { En = "rotate", Zh = "转点" });
        var feedback = new[] { new FeedbackRecord { TermWord = "rotate", TermTarget = "转点" } };

        var s = TermSuggestions.Collect(store, feedback);
        Assert.Equal(4, s.Count);
        Assert.Equal("add", s.Single(x => x.En == "zorp drop").Kind);
        Assert.True(s.Single(x => x.En == "zorp drop").FromConversation);
        var change = s.Single(x => x.En == "chopper");
        Assert.Equal(("change", "直升机", "cod"), (change.Kind, change.BuiltInZh, change.Pack));
        Assert.Equal("remove", s.Single(x => x.En == "gas").Kind);
        Assert.True(s.Single(x => x.En == "rotate").FromConversation); // 反馈里改正过
        Assert.True(s[0].FromConversation); // 对话记录里改正的排在前面
    }

    [Fact]
    public void Collect_SkipsEntriesIdenticalToBuiltIn()
    {
        var b = TermStore.LoadBuiltInPacks().First(p => p.Id == "fps").Entries.First(e => e.En == "chopper").Clone();
        Assert.Empty(TermSuggestions.Collect(StoreWith(b)));
    }

    [Fact]
    public void IssueUrl_ContainsTermsOnly_AndFallsBackToAttachmentWhenTooLong()
    {
        var items = new List<TermSuggestion> { new() { Pack = "cod", En = "juggy", Zh = "重甲兵", FromConversation = true } };
        var url = TermSuggestions.IssueUrl(items, "1.0.5", out var attach);
        Assert.False(attach);
        Assert.StartsWith(TermSuggestions.IssueBase + "?labels=term-suggestion", url);
        Assert.Contains(Uri.EscapeDataString("重甲兵"), url);

        var many = Enumerable.Range(0, 300).Select(i => new TermSuggestion { Pack = "cod", En = "word" + i, Zh = "词" + i }).ToList();
        var longUrl = TermSuggestions.IssueUrl(many, "1.0.5", out attach);
        Assert.True(attach);
        Assert.True(longUrl.Length <= TermSuggestions.MaxUrlLength);
    }

    [Fact]
    public void Aggregate_CountsVotesAcrossFiles()
    {
        var a = new TermSuggestionFile { Items = [new() { Pack = "cod", En = "Juggy", Zh = "重甲兵" }, new() { Pack = "cod", En = "uav", Zh = "无人机" }] };
        var b = new TermSuggestionFile { Items = [new() { Pack = "cod", En = "juggy", Zh = "重甲兵", FromConversation = true }] };
        var c = new TermSuggestionFile { Items = [new() { Pack = "cod", En = "juggy", Zh = "重装兵" }] };
        var r = TermSuggestions.Aggregate([a, b, c]);
        Assert.Equal(("cod", "juggy", "重甲兵", 2, true), (r[0].Pack, r[0].En, r[0].Zh, r[0].Count, r[0].FromConversation));
        Assert.Equal(3, r.Count);
        var roundTrip = TermSuggestions.FromJson(TermSuggestions.ToJson(a.Items, "1.0.5"));
        Assert.Equal(2, roundTrip.Items.Count);
    }
}
