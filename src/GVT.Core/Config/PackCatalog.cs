using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Config;

/// <summary>社区术语包索引里的一项（community/packs/index.json）。</summary>
public sealed class PackIndexEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>游戏名（中文），列表里按它分组、筛选。</summary>
    public string Game { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>继承哪个内置包（通常是 fps 或某个游戏包）。</summary>
    public string? Extends { get; set; }
    public int Entries { get; set; }
    public int Callouts { get; set; }
    /// <summary>包文件相对 community/packs/ 的路径，如 overwatch2.json。</summary>
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Updated { get; set; } = "";
}

public sealed class PackIndex
{
    public int Schema { get; set; } = 1;
    public List<PackIndexEntry> Packs { get; set; } = new();
}

/// <summary>一个社区术语包在本机的状态。</summary>
public enum PackInstallState { NotInstalled, Installed, UpdateAvailable }

/// <summary>
/// 社区术语包：从 GitHub 仓库的 community/packs/ 读索引、下载术语包。
/// 先连 raw.githubusercontent.com，连不上（国内常见）自动换 jsDelivr 镜像；下载后核对索引里的 SHA-256 再导入。
/// </summary>
public sealed class PackCatalog
{
    public const string Folder = "community/packs";
    public static readonly string[] DefaultBases =
    {
        $"https://raw.githubusercontent.com/{UpdateChecker.Repo}/main/{Folder}/",
        $"https://cdn.jsdelivr.net/gh/{UpdateChecker.Repo}@main/{Folder}/",
    };
    /// <summary>投稿说明（在软件里点“我也要分享”打开）。</summary>
    public const string ContributeUrl = $"https://github.com/{UpdateChecker.Repo}/blob/main/{Folder}/README.md";

    private readonly HttpClient _http;
    private readonly IReadOnlyList<string> _bases;
    /// <summary>上次成功的地址排在前面，下载包时先用它。</summary>
    private string? _working;

    public PackCatalog(HttpClient? http = null, IReadOnlyList<string>? bases = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GameVoiceTranslator", UpdateChecker.CurrentVersion.ToString(3)));
        _bases = bases ?? DefaultBases;
    }

    private IEnumerable<string> Bases => _working != null ? new[] { _working }.Concat(_bases.Where(b => b != _working)) : _bases;

    /// <summary>依次试各个地址，返回第一个成功的内容。全部失败时抛出最后一个错误。</summary>
    private async Task<byte[]> GetAsync(string relative, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var b in Bases)
        {
            try
            {
                var bytes = await _http.GetByteArrayAsync(b + relative, ct).ConfigureAwait(false);
                _working = b;
                return bytes;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                Log.Warn($"读取社区术语包失败（{b}）：{ex.Message}");
                last = ex;
            }
        }
        throw new HttpRequestException(T("连不上社区术语包索引（GitHub 和镜像都失败了），请稍后再试"), last);
    }

    public async Task<PackIndex> FetchIndexAsync(CancellationToken ct = default)
        => ParseIndex(await GetAsync("index.json", ct).ConfigureAwait(false));

    public static PackIndex ParseIndex(byte[] json)
    {
        var index = JsonSerializer.Deserialize<PackIndex>(json, AppConfig.JsonOptions) ?? throw new InvalidDataException(T("索引文件格式不对"));
        if (index.Schema > 1) Log.Warn($"社区术语包索引格式版本 {index.Schema} 比软件支持的新，部分信息可能显示不全");
        index.Packs.RemoveAll(p => string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.File) || p.File.Contains(".."));
        return index;
    }

    /// <summary>下载一个包，核对 SHA-256 并确认能解析，保存到临时文件，返回路径（交给 TermStore.Import）。</summary>
    public async Task<string> DownloadAsync(PackIndexEntry entry, CancellationToken ct = default)
    {
        var bytes = await GetAsync(entry.File, ct).ConfigureAwait(false);
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("下载的术语包校验不通过（可能下载不完整，或索引还没更新），请稍后再试"));
        var pack = JsonSerializer.Deserialize<TermPack>(bytes, AppConfig.JsonOptions);
        if (pack == null || pack.Entries.Count == 0) throw new InvalidDataException(T("不是有效的术语包文件"));
        if (!string.Equals(pack.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(T("术语包内容和索引对不上"));
        var dir = Path.Combine(Path.GetTempPath(), "gvt-packs");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, entry.Id + ".json");
        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        return path;
    }

    /// <summary>这个社区包在本机装没装、有没有新版本（按 Id 找已导入的包，比较版本号）。</summary>
    public static PackInstallState StateOf(PackIndexEntry entry, IEnumerable<TermPack> installed)
    {
        var mine = installed.FirstOrDefault(p => !p.BuiltIn && string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (mine == null) return PackInstallState.NotInstalled;
        return CompareVersions(entry.Version, mine.Version) > 0 ? PackInstallState.UpdateAvailable : PackInstallState.Installed;
    }

    /// <summary>比较术语包版本号（“2026.12.17”“1.2”之类，按点分段的数字比较；不是数字的段按字符串比较）。</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = (a ?? "").Trim().TrimStart('v', 'V').Split('.', '-');
        var pb = (b ?? "").Trim().TrimStart('v', 'V').Split('.', '-');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : "0";
            var y = i < pb.Length ? pb[i] : "0";
            int c = long.TryParse(x, out var nx) && long.TryParse(y, out var ny) ? nx.CompareTo(ny) : string.CompareOrdinal(x, y);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    /// <summary>维护用：按一个目录里的社区包重新生成索引（数词条、算 SHA-256）。已有索引里的作者、更新日期保留。</summary>
    public static PackIndex BuildIndex(string folder, PackIndex? previous = null)
    {
        var index = new PackIndex();
        foreach (var f in Directory.GetFiles(folder, "*.json").Where(f => !Path.GetFileName(f).Equals("index.json", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(f);
            var p = JsonSerializer.Deserialize<TermPack>(bytes, AppConfig.JsonOptions) ?? throw new InvalidDataException(f);
            var old = previous?.Packs.FirstOrDefault(x => x.Id == p.Id);
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            index.Packs.Add(new PackIndexEntry
            {
                Id = p.Id,
                Name = p.Name,
                Game = p.GameZh,
                Version = p.Version,
                Author = p.Author is { Length: > 0 } a ? a : old?.Author ?? "",
                Description = p.Description,
                Extends = p.Extends,
                Entries = p.Entries.Count,
                Callouts = p.Callouts.Count,
                File = Path.GetFileName(f),
                Sha256 = sha,
                Updated = old != null && old.Sha256 == sha ? old.Updated : DateTime.Now.ToString("yyyy-MM-dd"),
            });
        }
        return index;
    }
}
