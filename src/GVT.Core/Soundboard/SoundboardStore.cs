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
}

/// <summary>
/// 语音包：配置目录下 soundboard\ 文件夹，soundboard.json 记录列表和顺序，音频文件复制在同一文件夹里。
/// </summary>
public sealed class SoundboardStore
{
    /// <summary>能添加的音频格式（Windows 自带解码器能解的）。</summary>
    public static readonly string[] Extensions = { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac" };
    /// <summary>一段最长多少秒（防止误把整首歌加进来，一点就放好几分钟）。</summary>
    public const double MaxSeconds = 120;

    private readonly object _lock = new();
    private readonly List<SoundClip> _clips = new();

    public SoundboardStore(string configDir)
    {
        Directory = Path.Combine(configDir, "soundboard");
        Load();
    }

    public string Directory { get; }
    private string IndexPath => Path.Combine(Directory, "soundboard.json");

    public IReadOnlyList<SoundClip> Clips { get { lock (_lock) return _clips.ToList(); } }

    public string PathOf(SoundClip c) => Path.Combine(Directory, c.File);

    private sealed class Index { public List<SoundClip> Clips { get; set; } = new(); }

    private void Load()
    {
        lock (_lock)
        {
            _clips.Clear();
            if (!System.IO.File.Exists(IndexPath)) return;
            try
            {
                var idx = JsonSerializer.Deserialize<Index>(System.IO.File.ReadAllText(IndexPath), AppConfig.JsonOptions);
                if (idx != null) _clips.AddRange(idx.Clips.Where(c => !string.IsNullOrWhiteSpace(c.File)));
            }
            catch (JsonException) { }
        }
    }

    private void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = IndexPath + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(new Index { Clips = _clips }, AppConfig.JsonOptions));
        System.IO.File.Move(tmp, IndexPath, true);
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

    public void Remove(string id)
    {
        lock (_lock)
        {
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
            var c = _clips.FirstOrDefault(x => x.Id == id);
            if (c == null || string.IsNullOrWhiteSpace(name)) return;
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
