using GVT.Core.Soundboard;

namespace GVT.Tests;

public class SoundboardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-sb-" + Guid.NewGuid().ToString("N"));

    public SoundboardTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>写一段立体声正弦波 wav。</summary>
    private string Wav(string name, double seconds, int rate = 44100)
    {
        var path = Path.Combine(_dir, name);
        using var w = new NAudio.Wave.WaveFileWriter(path, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(rate, 2));
        var buf = new float[(int)(rate * seconds) * 2];
        for (int i = 0; i < buf.Length / 2; i++) buf[2 * i] = buf[2 * i + 1] = 0.3f * (float)Math.Sin(2 * Math.PI * 440 * i / rate);
        w.WriteSamples(buf, 0, buf.Length);
        return path;
    }

    [Fact]
    public void Add_CopiesFile_DecodesToMono_AndPersists()
    {
        var cfg = Path.Combine(_dir, "cfg");
        var store = new SoundboardStore(cfg);
        var clip = store.Add(Wav("噢耶.wav", 1.5));
        Assert.Equal("噢耶", clip.Name);
        Assert.Equal(1.5, clip.Seconds, 2);
        Assert.True(File.Exists(store.PathOf(clip)));

        // 同名再加一次：另存一份，不覆盖
        var again = store.Add(Wav("噢耶.wav", 0.5));
        Assert.NotEqual(clip.File, again.File);

        var (pcm, rate) = SoundDecoder.DecodeMono(store.PathOf(clip));
        Assert.Equal(44100, rate);
        Assert.Equal(66150, pcm.Length);

        store.Rename(again.Id, "短的");
        var reloaded = new SoundboardStore(cfg);
        Assert.Equal(new[] { "噢耶", "短的" }, reloaded.Clips.Select(c => c.Name));

        reloaded.Remove(clip.Id);
        Assert.False(File.Exists(reloaded.PathOf(clip)));
        Assert.Single(new SoundboardStore(cfg).Clips);
    }

    [Fact]
    public void Add_RejectsTooLong_Unsupported_AndBroken()
    {
        var store = new SoundboardStore(Path.Combine(_dir, "cfg"));
        Assert.Throws<InvalidDataException>(() => store.Add(Wav("long.wav", SoundboardStore.MaxSeconds + 1, 8000)));
        var txt = Path.Combine(_dir, "a.txt");
        File.WriteAllText(txt, "x");
        Assert.Throws<InvalidDataException>(() => store.Add(txt));
        var broken = Path.Combine(_dir, "broken.mp3");
        File.WriteAllBytes(broken, new byte[] { 1, 2, 3, 4 });
        Assert.Throws<InvalidDataException>(() => store.Add(broken));
        Assert.Empty(store.Clips);
        Assert.False(Directory.Exists(store.Directory) && Directory.EnumerateFiles(store.Directory, "*.wav").Any());
    }

    /// <summary>做一个自带语音包文件夹：两段音频 + 清单。</summary>
    private string Official()
    {
        var dir = Path.Combine(_dir, "official");
        Directory.CreateDirectory(dir);
        File.Copy(Wav("a.wav", 0.5), Path.Combine(dir, "001.wav"));
        File.Copy(Wav("b.wav", 0.8), Path.Combine(dir, "002.wav"));
        var m = new SoundboardManifest { Clips = [new SoundClip { Id = "o001", Name = "噢耶", File = "001.wav" }, new SoundClip { Id = "o002", Name = "救我", File = "002.wav" }] };
        SoundboardStore.FillManifest(m, dir);
        File.WriteAllText(Path.Combine(dir, SoundboardStore.ManifestName), System.Text.Json.JsonSerializer.Serialize(m));
        return dir;
    }

    [Fact]
    public void Official_ListedFirst_CanBeHiddenRenamedAndRestored_FilesStay()
    {
        var off = Official();
        var cfg = Path.Combine(_dir, "cfg");
        var store = new SoundboardStore(cfg, off);
        var mine = store.Add(Wav("我的.wav", 1));
        Assert.Equal(new[] { "噢耶", "救我", "我的" }, store.Clips.Select(c => c.Name));
        Assert.True(store.Clips[0].BuiltIn);
        Assert.Equal(Path.Combine(off, "001.wav"), store.PathOf(store.Clips[0]));
        Assert.Equal(Path.Combine(store.Directory, mine.File), store.PathOf(store.Clips[2]));

        store.Remove("o001");
        store.Rename("o002", "救救我");
        Assert.True(File.Exists(Path.Combine(off, "001.wav")));   // 自带的只隐藏，不删文件
        var reloaded = new SoundboardStore(cfg, off);
        Assert.Equal(new[] { "救救我", "我的" }, reloaded.Clips.Select(c => c.Name));
        Assert.Equal(1, reloaded.HiddenOfficialCount);

        reloaded.RestoreOfficial();
        Assert.Equal(new[] { "噢耶", "救我", "我的" }, new SoundboardStore(cfg, off).Clips.Select(c => c.Name));
    }

    [Fact]
    public void UserCopyOfAnOfficialClip_IsDroppedFromTheList_KeepingTheFile()
    {
        var off = Official();
        var cfg = Path.Combine(_dir, "cfg");
        // 1.0.4 时用户自己加过同一个文件（升级后它成了自带的）
        var old = new SoundboardStore(cfg);
        var copy = old.Add(Path.Combine(off, "002.wav"));
        old.Rename(copy.Id, "救命");
        old.Add(Wav("别的.wav", 1));

        var store = new SoundboardStore(cfg, off);
        Assert.Equal(new[] { "噢耶", "救命", "别的" }, store.Clips.Select(c => c.Name)); // 改过的名字留给自带的那段
        Assert.True(store.Clips[1].BuiltIn);
        Assert.True(File.Exists(Path.Combine(store.Directory, copy.File)));
    }

    [Fact]
    public void LoudnessGain_TurnsLoudDownAndQuietUp_WithinLimits()
    {
        float[] Tone(float amp) => Enumerable.Range(0, 16000).Select(i => amp * (float)Math.Sin(2 * Math.PI * 440 * i / 16000)).ToArray();
        Assert.Equal(0.4, SoundboardStore.LoudnessGain(Tone(0.99f), 16000), 2);
        Assert.Equal(2.0, SoundboardStore.LoudnessGain(Tone(0.02f), 16000), 2);
        var g = SoundboardStore.LoudnessGain(Tone(0.18f), 16000);
        Assert.InRange(g, 0.9, 1.1);
        Assert.Equal(1.0, SoundboardStore.LoudnessGain(new float[16000], 16000)); // 全是静音
    }

    [Fact]
    public void RepoOfficialPack_ManifestMatchesFiles()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        var dir = Path.Combine(root!, "assets", "soundboard");
        var m = System.Text.Json.JsonSerializer.Deserialize<SoundboardManifest>(File.ReadAllText(Path.Combine(dir, SoundboardStore.ManifestName)))!;
        Assert.NotEmpty(m.Clips);
        Assert.Equal(m.Clips.Count, m.Clips.Select(c => c.Id).Distinct().Count());
        Assert.Equal(m.Clips.Count, m.Clips.Select(c => c.Sha).Distinct().Count());
        foreach (var c in m.Clips)
        {
            var path = Path.Combine(dir, c.File);
            Assert.True(File.Exists(path), c.File);
            Assert.Equal(c.Sha, SoundboardStore.FileSha(path)); // 换了文件要重新运行 GVT.Replay soundboard-manifest
            Assert.InRange(c.Seconds, 0.1, SoundboardStore.MaxSeconds);
        }
    }
}
