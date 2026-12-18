using System.Net;
using System.Security.Cryptography;
using System.Text;
using GVT.Core.Maintenance;

namespace GVT.Tests;

public class MaintenanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-maint-" + Guid.NewGuid().ToString("N"));

    public MaintenanceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ---------- 日志清理 ----------

    private string MakeFile(string rel, int kb, DateTime time)
    {
        var p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[kb * 1024]);
        File.SetLastWriteTime(p, time);
        return p;
    }

    [Fact]
    public void Clean_DeletesOldestUntilBelowNinetyPercent()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0);
        var oldest = MakeFile("utterances/a.wav", 400, now.AddDays(-3));
        var older = MakeFile("app-1.log", 400, now.AddDays(-2));
        var newer = MakeFile("utterances/b.wav", 400, now.AddDays(-1));
        // 1200 KB，上限 1000 KB → 删到 900 KB 以下：只删最旧的一个就够
        var r = LogJanitor.Clean(_dir, 1000 * 1024, null, now);
        Assert.Equal(1, r.FilesDeleted);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(older));
        Assert.True(File.Exists(newer));
        Assert.Equal(800 * 1024, r.BytesAfter);
    }

    [Fact]
    public void Clean_KeepsProtectedAndRecentFiles()
    {
        var now = DateTime.Now;
        var current = MakeFile("app-current.log", 600, now.AddDays(-5));
        var recent = MakeFile("utterances/recent.wav", 600, now.AddMinutes(-2));
        var old = MakeFile("utterances/old.wav", 600, now.AddDays(-1));
        var r = LogJanitor.Clean(_dir, 1000 * 1024, new[] { current }, now);
        Assert.True(File.Exists(current));
        Assert.True(File.Exists(recent));
        Assert.False(File.Exists(old));
        Assert.Equal(1, r.FilesDeleted);
    }

    [Fact]
    public void Clean_UnlimitedOrUnderLimit_DoesNothing()
    {
        MakeFile("a.log", 100, DateTime.Now.AddDays(-9));
        Assert.Equal(0, LogJanitor.Clean(_dir, 0).FilesDeleted);
        Assert.Equal(0, LogJanitor.Clean(_dir, 1024 * 1024).FilesDeleted);
        Assert.Equal(0, LogJanitor.Clean(Path.Combine(_dir, "missing"), 1).FilesDeleted);
    }

    // ---------- 版本号 ----------

    [Theory]
    [InlineData("v1.0.3", "1.0.3")]
    [InlineData("1.0.3", "1.0.3")]
    [InlineData("1.0.3+abc123", "1.0.3")]
    [InlineData("v1.1", "1.1.0")]
    [InlineData("1.0.3.0", "1.0.3")]
    [InlineData("v1.0.10-beta", "1.0.10")]
    public void ParseVersion_Normalizes(string s, string expected)
        => Assert.Equal(Version.Parse(expected), UpdateChecker.ParseVersion(s));

    [Fact]
    public void ParseVersion_ComparesNumerically()
        => Assert.True(UpdateChecker.ParseVersion("1.0.10") > UpdateChecker.ParseVersion("v1.0.9"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void ParseVersion_BadInput_IsNull(string? s) => Assert.Null(UpdateChecker.ParseVersion(s));

    [Theory]
    [InlineData("ABCDEF0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789", true)]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789  GameVoiceTranslator-Setup-1.0.3.exe\n", true)]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789 *GameVoiceTranslator-Setup-1.0.3.exe", true)]
    [InlineData("not a hash", false)]
    [InlineData("abcdef", false)]
    public void ParseSha_AcceptsCommonFormats(string text, bool ok)
        => Assert.Equal(ok, UpdateChecker.ParseSha(text) is { Length: 64 } h && h == h.ToLowerInvariant());

    // ---------- 检查与下载（用假的 HTTP） ----------

    private static string ReleaseJson(string tag, bool prerelease = false, bool withSha = true) => $$"""
        {
          "tag_name": "{{tag}}", "name": "游戏双译 {{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
          "body": "## 新功能\n- **术语包**", "html_url": "https://github.com/x/y/releases/tag/{{tag}}",
          "assets": [
            { "name": "GameVoiceTranslator-Setup-{{tag.TrimStart('v')}}.exe", "browser_download_url": "https://dl/setup.exe", "size": 5 }
            {{(withSha ? $$""", { "name": "GameVoiceTranslator-Setup-{{tag.TrimStart('v')}}.exe.sha256", "browser_download_url": "https://dl/setup.exe.sha256", "size": 90 }""" : "")}}
          ]
        }
        """;

    private sealed class FakeHttp(Func<string, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(handle(request.RequestUri!.ToString()));
    }

    private static HttpResponseMessage Ok(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8) };
    private static HttpResponseMessage Ok(byte[] b) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(b) };

    [Fact]
    public async Task Check_FindsNewerRelease_AndRespectsSkip()
    {
        var u = new UpdateChecker(new HttpClient(new FakeHttp(_ => Ok(ReleaseJson("v1.0.4")))));
        var r = await u.CheckAsync(new Version(1, 0, 3), null);
        Assert.NotNull(r);
        Assert.Equal(new Version(1, 0, 4), r!.Version);
        Assert.EndsWith(".exe", r.InstallerName);
        Assert.NotNull(r.ShaUrl);
        Assert.Null(await u.CheckAsync(new Version(1, 0, 3), "1.0.4"));
        Assert.Null(await u.CheckAsync(new Version(1, 0, 4), null));
        Assert.Null(await u.CheckAsync(new Version(1, 0, 5), null));
    }

    [Fact]
    public async Task Check_ReleaseWhoseInstallerIsStillUploading_IsNotOfferedYet()
    {
        // 刚发布、CI 还没上传安装包：不提示（否则点“更新”会报“这个版本没有安装包”）
        var noAssets = """{ "tag_name": "v1.0.6", "name": "1.0.6", "draft": false, "prerelease": false, "body": "", "html_url": "x", "assets": [] }""";
        Assert.Null(await new UpdateChecker(new HttpClient(new FakeHttp(_ => Ok(noAssets)))).CheckAsync(new Version(1, 0, 5), null));
        // 只传了安装包、还没传校验文件：也先不提示
        Assert.Null(await new UpdateChecker(new HttpClient(new FakeHttp(_ => Ok(ReleaseJson("v1.0.6", withSha: false))))).CheckAsync(new Version(1, 0, 5), null));
    }

    [Fact]
    public async Task Check_IgnoresPrerelease()
    {
        var u = new UpdateChecker(new HttpClient(new FakeHttp(_ => Ok(ReleaseJson("v2.0.0", prerelease: true)))));
        Assert.Null(await u.CheckAsync(new Version(1, 0, 3), null));
    }

    [Fact]
    public async Task Download_VerifiesSha()
    {
        var payload = Encoding.ASCII.GetBytes("hello");
        var good = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var u = new UpdateChecker(new HttpClient(new FakeHttp(url => url.EndsWith(".sha256") ? Ok(good + "  setup.exe") : Ok(payload))));
        var r = UpdateCheckerTestRelease("v9.9.1");
        var path = await u.DownloadAsync(r, null);
        Assert.Equal(payload, File.ReadAllBytes(path));
        File.Delete(path);
    }

    [Fact]
    public async Task Download_RejectsMismatch_AndMissingSha()
    {
        var u = new UpdateChecker(new HttpClient(new FakeHttp(url => url.EndsWith(".sha256") ? Ok(new string('0', 64)) : Ok(Encoding.ASCII.GetBytes("evil")))));
        var r = UpdateCheckerTestRelease("v9.9.2");
        await Assert.ThrowsAsync<InvalidDataException>(() => u.DownloadAsync(r, null));
        Assert.False(File.Exists(Path.Combine(UpdateChecker.DownloadDirectory, r.InstallerName!)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => u.DownloadAsync(r with { ShaUrl = null }, null));
    }

    private static ReleaseInfo UpdateCheckerTestRelease(string tag)
        => UpdateChecker.Parse(ReleaseJson(tag))! with { InstallerName = $"gvt-test-{Guid.NewGuid():N}.exe" };
}
