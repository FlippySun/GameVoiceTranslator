namespace GVT.Core.Audio;

/// <summary>
/// 估计“说话时”有多响（线性 RMS），用来让按住说原声和译音一样大。
/// 按 20 ms 分块，只看最近约 10 秒有声的块；停顿、呼吸这类比平均低 10 dB 以上的块不算。
/// </summary>
public sealed class SpeechLevel
{
    private const float Floor = 0.0056f * 0.0056f; // -45 dBFS 以下当作没在说话
    private const int MinBlocks = 25;              // 不到 0.5 秒的声音还说明不了问题
    private readonly object _lock = new();
    private readonly Queue<float> _blocks = new();
    private readonly float _fallback;
    private double _sum;
    private int _frames;

    public SpeechLevel(float fallbackDb) => _fallback = MathF.Pow(10, fallbackDb / 20);

    public void Push(ReadOnlySpan<float> interleaved, int channels, int rate)
    {
        int size = rate / 50;
        lock (_lock)
            for (int i = 0; i + channels <= interleaved.Length; i += channels)
            {
                float v = 0;
                for (int c = 0; c < channels; c++) v += interleaved[i + c];
                v /= channels;
                _sum += v * v;
                if (++_frames < size) continue;
                float power = (float)(_sum / _frames);
                (_sum, _frames) = (0, 0);
                if (power < Floor) continue;
                _blocks.Enqueue(power);
                if (_blocks.Count > 500) _blocks.Dequeue();
            }
    }

    /// <summary>还没量够时返回默认值。</summary>
    public float Rms
    {
        get
        {
            lock (_lock)
            {
                if (_blocks.Count < MinBlocks) return _fallback;
                float gate = _blocks.Average() * 0.1f;
                return MathF.Sqrt(_blocks.Where(p => p >= gate).Average());
            }
        }
    }
}
