using System.Text.Json;
using GVT.Core.Config;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Soundboard;

/// <summary>语音包里的一段音频。</summary>
public sealed class SoundClip
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    /// <summary>显示的名字（默认是文件名）。</summary>
    public string Name { get; set; } = "";
    /// <summary>soundboard 文件夹里的文件名（添加时复制进来，原文件删了也不影响）。</summary>
    public string File { get; set; } = "";
    public double Seconds { get; set; }
    /// <summary>文件内容的 SHA-256（前 16 位）：用来认出用户自己加的、和自带语音包一模一样的文件。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Sha { get; set; }
    /// <summary>播放时乘的音量（自带语音包按响度统一过；用户加的为 1）。</summary>
    public float Gain { get; set; } = 1f;
    /// <summary>软件自带的（在安装目录里，不能删文件，只能隐藏）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BuiltIn { get; set; }
}

/// <summary>自带语音包清单（安装目录 soundboard\official.json）。</summary>
public sealed class SoundboardManifest
{
    public int Schema { get; set; } = 1;
    public List<SoundClip> Clips { get; set; } = new();
}

/// <summary>
/// 语音包：自带的一组（安装目录 soundboard\，official.json 列出）在前，用户自己加的在后。
/// 用户的放在配置目录下 soundboard\ 文件夹，soundboard.json 记录列表、顺序，以及隐藏了哪些自带的、给自带的改过的名字。
/// </summary>
public sealed class SoundboardStore
{
    public const string ManifestName = "official.json";
    /// <summary>能添加的音频格式（Windows 自带解码器能解的）。</summary>
    public static readonly string[] Extensions = { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac" };
    /// <summary>一段最长多少秒（防止误把整首歌加进来，一点就放好几分钟）。</summary>
    public const double MaxSeconds = 120;

    private readonly object _lock = new();
    private readonly List<SoundClip> _clips = new();
    private readonly List<SoundClip> _official = new();
    private readonly HashSet<string> _hidden = new();
    private readonly Dictionary<string, string> _officialNames = new();

    /// <param name="officialDir">自带语音包所在文件夹（安装目录\soundboard）；null 或不存在 = 没有自带的。</param>
    public SoundboardStore(string configDir, string? officialDir = null)
    {
        Directory = Path.Combine(configDir, "soundboard");
        OfficialDirectory = officialDir;
        Load();
    }

    public string Directory { get; }
    public string? OfficialDirectory { get; }
    private string IndexPath => Path.Combine(Directory, "soundboard.json");

    /// <summary>显示的顺序：自带的（没隐藏的）在前，自己加的在后。</summary>
    public IReadOnlyList<SoundClip> Clips
    {
        get
        {
            lock (_lock)
                return _official.Where(c => !_hidden.Contains(c.Id))
                    .Select(c => new SoundClip { Id = c.Id, Name = _officialNames.GetValueOrDefault(c.Id, c.Name), File = c.File, Seconds = c.Seconds, Gain = c.Gain, Sha = c.Sha, BuiltIn = true })
                    .Concat(_clips).ToList();
        }
    }

    /// <summary>隐藏了几段自带的（大于 0 时界面上显示“恢复默认”）。</summary>
    public int HiddenOfficialCount { get { lock (_lock) return _official.Count(c => _hidden.Contains(c.Id)); } }

    public string PathOf(SoundClip c) => Path.Combine(c.BuiltIn ? OfficialDirectory ?? Directory : Directory, c.File);

    private sealed class Index
    {
        public List<SoundClip> Clips { get; set; } = new();
        /// <summary>隐藏的自带语音（Id）。</summary>
        public List<string> HiddenOfficial { get; set; } = new();
        /// <summary>给自带语音改的名字（Id → 名字）。</summary>
        public Dictionary<string, string> OfficialNames { get; set; } = new();
    }

    private void Load()
    {
        lock (_lock)
        {
            _clips.Clear();
            _official.Clear();
            _hidden.Clear();
            _officialNames.Clear();
            LoadOfficial();
            if (!System.IO.File.Exists(IndexPath)) return;
            try
            {
                var idx = JsonSerializer.Deserialize<Index>(System.IO.File.ReadAllText(IndexPath), AppConfig.JsonOptions);
                if (idx == null) return;
                _clips.AddRange(idx.Clips.Where(c => !string.IsNullOrWhiteSpace(c.File)));
                foreach (var h in idx.HiddenOfficial) _hidden.Add(h);
                foreach (var (k, v) in idx.OfficialNames) _officialNames[k] = v;
            }
            catch (JsonException) { }
            if (RemoveDuplicatesOfOfficial()) Save();
        }
    }

    private void LoadOfficial()
    {
        if (OfficialDirectory == null) return;
        var path = Path.Combine(OfficialDirectory, ManifestName);
        if (!System.IO.File.Exists(path)) return;
        try
        {
            var m = JsonSerializer.Deserialize<SoundboardManifest>(System.IO.File.ReadAllText(path), AppConfig.JsonOptions);
            if (m == null) return;
            foreach (var c in m.Clips.Where(c => !string.IsNullOrWhiteSpace(c.File) && System.IO.File.Exists(Path.Combine(OfficialDirectory, c.File))))
            {
                c.BuiltIn = true;
                _official.Add(c);
            }
        }
        catch (JsonException ex) { GVT.Core.Pipeline.Log.Warn("自带语音包清单读不了：" + ex.Message); }
    }

    /// <summary>
    /// 用户自己加过、和自带语音一模一样（同一个文件）的，去掉用户那份，免得列表里出现两遍（例如作者自己的语音包后来成了自带的）。
    /// 用户那份改过名字的，名字留给自带的那段。文件不删。返回有没有去掉。
    /// </summary>
    private bool RemoveDuplicatesOfOfficial()
    {
        var bySha = _official.Where(c => c.Sha != null).GroupBy(c => c.Sha!).ToDictionary(g => g.Key, g => g.First());
        if (bySha.Count == 0) return false;
        bool changed = false;
        foreach (var c in _clips.ToList())
        {
            var path = Path.Combine(Directory, c.File);
            if (c.Sha == null && System.IO.File.Exists(path)) { c.Sha = FileSha(path); changed = true; }
            if (c.Sha == null || !bySha.TryGetValue(c.Sha, out var o)) continue;
            _clips.Remove(c);
            _hidden.Remove(o.Id);
            // 用户自己改过名字（不是默认的文件名）才沿用
            if (c.Name != Path.GetFileNameWithoutExtension(c.File) && c.Name != o.Name && !_officialNames.ContainsKey(o.Id)) _officialNames[o.Id] = c.Name;
            // 用户那份文件留着不删（升级时不动用户的文件），只是不再出现在列表里
            changed = true;
        }
        return changed;
    }

    /// <summary>文件内容 SHA-256 的前 16 位。</summary>
    public static string FileSha(string path)
    {
        using var s = System.IO.File.OpenRead(path);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(s))[..16];
    }

    private void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = IndexPath + ".tmp";
        var idx = new Index { Clips = _clips, HiddenOfficial = _hidden.OrderBy(h => h, StringComparer.Ordinal).ToList(), OfficialNames = new(_officialNames) };
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(idx, AppConfig.JsonOptions));
        System.IO.File.Move(tmp, IndexPath, true);
    }

    /// <summary>
    /// 维护用：按清单里列的文件补上时长、SHA 和音量（响度统一到约 -18 dBFS，峰值不超过 0.95；只放大到 2 倍、缩小到 0.4 倍）。
    /// </summary>
    public static void FillManifest(SoundboardManifest m, string dir)
    {
        foreach (var c in m.Clips)
        {
            var path = Path.Combine(dir, c.File);
            var (samples, rate) = SoundDecoder.DecodeMono(path);
            c.Seconds = Math.Round(samples.Length / (double)rate, 2);
            c.Sha = FileSha(path);
            c.Gain = (float)Math.Round(LoudnessGain(samples, rate), 2);
        }
    }

    /// <summary>按有声部分（每 50 毫秒一段，低于 -45 dBFS 的段不算）的均方根算出让响度到 -18 dBFS 的倍数。</summary>
    internal static double LoudnessGain(float[] samples, int rate)
    {
        int win = Math.Max(1, rate / 20);
        double sum = 0; long n = 0; float peak = 0;
        for (int i = 0; i < samples.Length; i += win)
        {
            double e = 0; int len = Math.Min(win, samples.Length - i);
            for (int j = 0; j < len; j++) { var s = samples[i + j]; e += s * s; peak = Math.Max(peak, Math.Abs(s)); }
            if (len == 0 || Math.Sqrt(e / len) < 0.0056) continue; // -45 dBFS
            sum += e; n += len;
        }
        if (n == 0 || peak <= 0) return 1;
        var rms = Math.Sqrt(sum / n);
        var gain = Math.Pow(10, -18 / 20.0) / rms;
        gain = Math.Min(gain, 0.95 / peak);
        return Math.Clamp(gain, 0.4, 2.0);
    }

    /// <summary>把隐藏了的自带语音都显示回来、改过的名字也恢复。</summary>
    public void RestoreOfficial()
    {
        lock (_lock)
        {
            _hidden.Clear();
            _officialNames.Clear();
            Save();
        }
    }

    /// <summary>
    /// 添加一个音频文件：先试着解码（解不了或太长就抛出 InvalidDataException），再复制到语音包文件夹。
    /// </summary>
    public SoundClip Add(string sourcePath, string? name = null)
    {
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!Extensions.Contains(ext)) throw new InvalidDataException(T("不支持的格式：{0}", ext));
        var (samples, rate) = SoundDecoder.DecodeMono(sourcePath);
        var seconds = samples.Length / (double)rate;
        if (seconds > MaxSeconds) throw new InvalidDataException(T("太长了（{0} 秒），最长 {1} 秒", seconds.ToString("0"), MaxSeconds.ToString("0")));
        if (samples.Length == 0) throw new InvalidDataException(T("没有声音内容"));

        lock (_lock)
        {
            System.IO.Directory.CreateDirectory(Directory);
            var baseName = Path.GetFileNameWithoutExtension(sourcePath);
            var file = baseName + ext;
            for (int i = 2; System.IO.File.Exists(Path.Combine(Directory, file)); i++) file = $"{baseName} ({i}){ext}";
            System.IO.File.Copy(sourcePath, Path.Combine(Directory, file));
            var clip = new SoundClip { Name = string.IsNullOrWhiteSpace(name) ? baseName : name.Trim(), File = file, Seconds = Math.Round(seconds, 2) };
            _clips.Add(clip);
            Save();
            return clip;
        }
    }

    /// <summary>删除自己加的一段；自带的只隐藏（文件在安装目录里，以后可以“恢复默认”）。</summary>
    public void Remove(string id)
    {
        lock (_lock)
        {
            if (_official.Any(o => o.Id == id)) { _hidden.Add(id); Save(); return; }
            var c = _clips.FirstOrDefault(x => x.Id == id);
            if (c == null) return;
            _clips.Remove(c);
            Save();
            try { System.IO.File.Delete(PathOf(c)); } catch { }
        }
    }

    public void Rename(string id, string name)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (_official.Any(o => o.Id == id)) { _officialNames[id] = name.Trim(); Save(); return; }
            var c = _clips.FirstOrDefault(x => x.Id == id);
            if (c == null) return;
            c.Name = name.Trim();
            Save();
        }
    }
}

/// <summary>把音频文件解码成单声道浮点采样（保持原采样率，播放时再按设备重采样）。</summary>
public static class SoundDecoder
{
    public static (float[] Samples, int Rate) DecodeMono(string path)
    {
        try
        {
            using var reader = new NAudio.Wave.AudioFileReader(path);
            int ch = reader.WaveFormat.Channels, rate = reader.WaveFormat.SampleRate;
            var mono = new List<float>((int)Math.Min(reader.Length / 4 / Math.Max(1, ch), 48000 * 200));
            var buf = new float[rate * ch];
            int n;
            while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i + ch <= n; i += ch)
                {
                    float s = 0;
                    for (int c = 0; c < ch; c++) s += buf[i + c];
                    mono.Add(s / ch);
                }
                if (mono.Count > rate * (SoundboardStore.MaxSeconds + 5)) break;
            }
            return (mono.ToArray(), rate);
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException(T("无法读取这个音频文件：") + ex.Message, ex);
        }
    }
}
