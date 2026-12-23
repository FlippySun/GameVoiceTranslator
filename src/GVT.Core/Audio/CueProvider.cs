using NAudio.Wave;

namespace GVT.Core.Audio;

/// <summary>耳机里的短提示音种类。</summary>
public enum Cue
{
    /// <summary>“刚才那句不对”记下了。</summary>
    Marked,
    /// <summary>队友在叫你 / 问你。</summary>
    AskedYou,
}

/// <summary>单独的一路提示音：平时是静音，Play 后立刻放出来，不进翻译播报的队列。</summary>
public sealed class CueProvider : ISampleProvider
{
    private readonly object _lock = new();
    private float[] _data = [];
    private int _pos;

    public CueProvider(int rate, int channels) => WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);

    public WaveFormat WaveFormat { get; }
    public float Volume { get; set; } = 1f;

    /// <summary>放一个提示音；上一个还没放完就换成新的。</summary>
    public void Play(Cue cue)
    {
        var data = Make(cue, WaveFormat.SampleRate);
        lock (_lock) { _data = data; _pos = 0; }
    }

    /// <summary>两三个短音：记下了是由高到低的一声“嘟嘟”，叫你是由低到高的“叮咚”，不看屏幕也分得清。</summary>
    public static float[] Make(Cue cue, int rate)
    {
        (double Hz, double Seconds)[] notes = cue == Cue.Marked
            ? [(880, 0.07), (660, 0.09)]
            : [(784, 0.09), (1175, 0.16)];
        var pcm = new List<float>();
        foreach (var (hz, seconds) in notes)
        {
            int n = (int)(rate * seconds);
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)rate;
                double env = Math.Min(1, t / 0.008) * Math.Min(1, (n - i) / (rate * 0.03));
                pcm.Add((float)(0.22 * env * Math.Sin(2 * Math.PI * hz * t)));
            }
        }
        return pcm.ToArray();
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int channels = WaveFormat.Channels;
        lock (_lock)
            for (int i = 0; i < count; i += channels)
            {
                float v = _pos < _data.Length ? _data[_pos++] * Volume : 0;
                for (int c = 0; c < channels && i + c < count; c++)
                    buffer[offset + i + c] = c < 2 ? v : 0; // 多声道设备只用前左 / 前右
            }
        return count;
    }
}
