using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Maintenance;

/// <summary>GitHub 上的一个发布版本。</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Title, string Notes, string PageUrl,
    string? InstallerName, string? InstallerUrl, long InstallerSize, string? ShaUrl);

/// <summary>
/// 检查和下载新版本：读 GitHub 最新 Release，下载安装包并用同一个 Release 里的 .sha256 校验，
/// 然后在本程序退出后静默安装（安装包装完会自己重新打开软件）。
/// </summary>
public sealed class UpdateChecker
{
    public const string Repo = "FlippySun/GameVoiceTranslator";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

    private readonly HttpClient _http;

    public UpdateChecker(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GameVoiceTranslator", CurrentVersion.ToString(3)));
    }

    public static Version CurrentVersion
    {
        get
        {
            var asm = System.Reflection.Assembly.GetEntryAssembly();
            var info = asm?.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
            return ParseVersion(info) ?? asm?.GetName().Version ?? new Version(0, 0, 0);
        }
    }

    /// <summary>“v1.0.3” / “1.0.3” / “1.0.3+abc” / “1.0.3-beta” → 1.0.3；解析不了返回 null。</summary>
    public static Version? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var v)) return null;
        // 统一成三段，便于比较（1.0.3 和 1.0.3.0 相同）
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>有比 current 新、且没被跳过的正式版本时返回它，否则返回 null。网络错误抛异常。</summary>
    public async Task<ReleaseInfo?> CheckAsync(Version current, string? skippedVersion, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // 还没有任何正式版本
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var r = Parse(json);
        if (r == null || r.Version <= Normalize(current)) return null;
        if (ParseVersion(skippedVersion) is { } skip && skip == r.Version) return null;
        // 刚发布、安装包还在上传（CI 要几分钟）：先当作没有新版本，下次检查再提示
        if (r.InstallerUrl == null || r.ShaUrl == null) return null;
        return r;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    internal static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var version = ParseVersion(tag);
        if (version == null) return null;
        string? exeName = null, exeUrl = null, shaUrl = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets))
        {
            var list = assets.EnumerateArray().Select(a => (
                Name: a.GetProperty("name").GetString() ?? "",
                Url: a.GetProperty("browser_download_url").GetString() ?? "",
                Size: a.TryGetProperty("size", out var s) ? s.GetInt64() : 0)).ToList();
            var exe = list.FirstOrDefault(a => a.Name.StartsWith("GameVoiceTranslator-Setup", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (exe.Name != null && exe.Name.Length > 0)
            {
                (exeName, exeUrl, size) = (exe.Name, exe.Url, exe.Size);
                var sha = list.FirstOrDefault(a => a.Name.Equals(exe.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(sha.Name)) shaUrl = sha.Url;
            }
        }
        return new ReleaseInfo(version, tag,
            root.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } title ? title : tag,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage,
            exeName, exeUrl, size, shaUrl);
    }

    public static string DownloadDirectory => Path.Combine(Path.GetTempPath(), "GVT-update");

    /// <summary>下载安装包并校验 SHA-256，返回本地路径。校验不通过删除文件并抛异常。progress：0~1。</summary>
    public async Task<string> DownloadAsync(ReleaseInfo r, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (r.InstallerUrl == null || r.InstallerName == null) throw new InvalidOperationException(T("这个版本没有安装包"));
        if (r.ShaUrl == null) throw new InvalidOperationException(T("这个版本没有校验文件（.sha256），为了安全不自动安装"));

        var expected = ParseSha(await _http.GetStringAsync(r.ShaUrl, ct).ConfigureAwait(false))
            ?? throw new InvalidDataException(T("校验文件格式不对"));

        Directory.CreateDirectory(DownloadDirectory);
        var path = Path.Combine(DownloadDirectory, r.InstallerName);
        // 之前已经下好并且校验通过的，直接用
        if (File.Exists(path) && await HashAsync(path, ct).ConfigureAwait(false) == expected) { progress?.Report(1); return path; }

        var part = path + ".part";
        using (var resp = await _http.GetAsync(r.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? r.InstallerSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(part);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
            }
        }
        var actual = await HashAsync(part, ct).ConfigureAwait(false);
        if (actual != expected)
        {
            try { File.Delete(part); } catch { }
            throw new InvalidDataException(T("下载的安装包校验不通过（可能下载不完整或被篡改），已删除"));
        }
        File.Move(part, path, overwrite: true);
        progress?.Report(1);
        Log.Info($"新版本 {r.Version} 已下载并校验：{path}");
        return path;
    }

    /// <summary>sha256 文件：“hex”或“hex  文件名”（sha256sum 格式），也兼容 PowerShell Get-FileHash 的大写。</summary>
    internal static string? ParseSha(string text)
    {
        var token = text.Trim().Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token != null && token.Length == 64 && token.All(Uri.IsHexDigit) ? token.ToLowerInvariant() : null;
    }

    internal static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    /// <summary>
    /// 本程序退出后静默安装：等 3 秒（让本程序先退出、释放单实例锁），再运行安装包。
    /// 安装包在静默模式下装完会自动重新打开软件。调用方随后必须立即退出。
    /// </summary>
    public static void LaunchInstallerAfterExit(string installerPath)
    {
        var args = $"/c ping -n 4 127.0.0.1 >nul & start \"\" \"{installerPath}\" /SILENT /SUPPRESSMSGBOXES /NORESTART";
        Process.Start(new ProcessStartInfo("cmd.exe", args) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        Log.Info("退出并安装新版本：" + installerPath);
    }
}
