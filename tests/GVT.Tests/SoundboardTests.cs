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
}
