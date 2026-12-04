using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GVT.Core.Speakers;

/// <summary>
/// 说话人声纹向量：sherpa-onnx 导出的声纹模型（输入 [1, 帧数, 80] 的 Fbank，输出 [1, 维数]），结果归一化成单位向量。
/// 只在本机 CPU 上算，单线程，一句 2 秒的话约几十毫秒。
/// </summary>
public sealed class SpeakerEmbedder : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _input;
    private readonly Fbank _fbank = new();
    private readonly object _lock = new();

    public SpeakerEmbedder(string modelPath)
    {
        var opt = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _session = new InferenceSession(modelPath, opt);
        _input = _session.InputMetadata.Keys.First();
        Dimension = _session.OutputMetadata.Values.First().Dimensions.LastOrDefault();
    }

    public int Dimension { get; }

    /// <summary>算这段 16 kHz 音频的声纹向量；太短（不到 minSeconds 的有效语音）返回 null。</summary>
    public float[]? Embed(ReadOnlySpan<float> samples16k, double minSeconds = 0.8) => Embed(samples16k, out _, minSeconds);

    /// <summary>同上，另外给出去掉首尾静音后的语音时长（秒）。</summary>
    public float[]? Embed(ReadOnlySpan<float> samples16k, out double voicedSeconds, double minSeconds = 0.8)
    {
        var voiced = TrimSilence(samples16k);
        voicedSeconds = voiced.Length / (double)Fbank.SampleRate;
        if (voiced.Length < minSeconds * Fbank.SampleRate) return null;
        var feats = _fbank.Compute(voiced, out int frames);
        if (frames < 20) return null;
        var tensor = new DenseTensor<float>(feats, new[] { 1, frames, _fbank.NumBins });
        lock (_lock)
        {
            using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
            var v = results.First().AsEnumerable<float>().ToArray();
            return Normalize(v);
        }
    }

    internal static float[] Normalize(float[] v)
    {
        double n = 0;
        foreach (var x in v) n += x * x;
        n = Math.Sqrt(n);
        if (n < 1e-9) return v;
        for (int i = 0; i < v.Length; i++) v[i] = (float)(v[i] / n);
        return v;
    }

    /// <summary>去掉首尾的静音（按 20 ms 一块看能量），避免录音前后的空白影响声纹。</summary>
    internal static float[] TrimSilence(ReadOnlySpan<float> s)
    {
        const int block = 320;
        int blocks = s.Length / block;
        if (blocks == 0) return s.ToArray();
        var rms = new double[blocks];
        double peak = 0;
        for (int b = 0; b < blocks; b++)
        {
            double e = 0;
            for (int i = 0; i < block; i++) { var x = s[b * block + i]; e += x * x; }
            rms[b] = Math.Sqrt(e / block);
            peak = Math.Max(peak, rms[b]);
        }
        double th = Math.Max(peak * 0.05, 1e-4);
        int first = Array.FindIndex(rms, r => r > th), last = Array.FindLastIndex(rms, r => r > th);
        if (first < 0) return Array.Empty<float>();
        int start = Math.Max(0, (first - 2) * block), end = Math.Min(s.Length, (last + 3) * block);
        return s[start..end].ToArray();
    }

    public static float Cosine(float[] a, float[] b)
    {
        double d = 0;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) d += a[i] * b[i];
        return (float)d;
    }

    public void Dispose() => _session.Dispose();
}
