using static GVT.Core.Localization.Loc;

namespace GVT.Core.Audio;

/// <summary>声音复刻录音的检查结果。</summary>
public sealed record VoiceSampleReport(
    double TotalSeconds,
    double SpeechSeconds,
    double LongestPauseSeconds,
    double ClippedRatio,
    double SpeechDb,
    double NoiseDb,
    IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
    public double SnrDb => SpeechDb - NoiseDb;
}

/// <summary>
/// 声音复刻的录音：检查（有效说话够不够长、中间停顿、破音、音量、噪声），再整理成上传用的 WAV（24 kHz 单声道 16 位，裁掉首尾静音）。
/// 平台要求：推荐 10–20 秒、最长 60 秒、至少 5 秒连续朗读、停顿不超过 2 秒、不超过 10 MB。
/// </summary>
public static class VoiceSample
{
    public const double MinSpeechSeconds = 10;
    public const double MaxPauseSeconds = 2;
    public const double MaxSeconds = 60;
    public const int UploadRate = 24000;
    private const double FrameSeconds = 0.03;

    private static double Db(double rms) => 20 * Math.Log10(Math.Max(rms, 1e-6));

    /// <summary>每 30 毫秒一帧的均方根。</summary>
    private static double[] FrameRms(float[] mono, int rate)
    {
        int win = Math.Max(1, (int)(rate * FrameSeconds));
        var frames = new double[mono.Length / win];
        for (int f = 0; f < frames.Length; f++)
        {
            double e = 0;
            for (int i = f * win; i < (f + 1) * win; i++) e += mono[i] * mono[i];
            frames[f] = Math.Sqrt(e / win);
        }
        return frames;
    }

    /// <summary>哪些帧算“在说话”：比底噪（最安静的 10% 帧）高 12 dB 以上，且不低于 -45 dBFS。</summary>
    private static (bool[] Speech, double NoiseRms) Classify(double[] rms)
    {
        if (rms.Length == 0) return (Array.Empty<bool>(), 0);
        var sorted = rms.OrderBy(x => x).ToArray();
        var noise = sorted[(int)(sorted.Length * 0.1)];
        var threshold = Math.Max(noise * 4, 0.0056);
        return (rms.Select(r => r > threshold).ToArray(), noise);
    }

    public static VoiceSampleReport Analyze(float[] mono, int rate)
    {
        var rms = FrameRms(mono, rate);
        var (speech, noise) = Classify(rms);
        int first = Array.IndexOf(speech, true), last = Array.LastIndexOf(speech, true);
        double speechSec = speech.Count(s => s) * FrameSeconds;

        // 说话过程中最长的一段停顿（开头结尾的静音不算）
        int longest = 0, run = 0;
        for (int i = Math.Max(first, 0); i <= last; i++)
        {
            if (speech[i]) run = 0;
            else longest = Math.Max(longest, ++run);
        }

        int clipped = mono.Count(s => Math.Abs(s) >= 0.99f);
        double clippedRatio = mono.Length == 0 ? 0 : (double)clipped / mono.Length;
        var speechFrames = rms.Where((r, i) => speech[i]).ToArray();
        double speechDb = speechFrames.Length == 0 ? -120 : Db(Math.Sqrt(speechFrames.Average(r => r * r)));
        double noiseDb = Db(noise);

        var problems = new List<string>();
        if (speechSec < MinSpeechSeconds) problems.Add(T("有效说话只有 {0} 秒，至少要 {1} 秒，请多读一段", speechSec.ToString("0.0"), MinSpeechSeconds));
        if (longest * FrameSeconds > MaxPauseSeconds) problems.Add(T("中间停顿了 {0} 秒，最长 {1} 秒，请连贯地读", (longest * FrameSeconds).ToString("0.0"), MaxPauseSeconds));
        if (clippedRatio > 0.001) problems.Add(T("声音太大、有破音，请把麦克风音量调小一点或离远一点"));
        if (speechFrames.Length > 0 && speechDb < -35) problems.Add(T("声音太小，请靠近麦克风或调大麦克风音量"));
        if (speechFrames.Length > 0 && speechDb - noiseDb < 15) problems.Add(T("背景噪声比较大，请换个安静的地方再录"));
        if (mono.Length / (double)rate > MaxSeconds) problems.Add(T("录音太长（最长 {0} 秒）", MaxSeconds));
        return new VoiceSampleReport(mono.Length / (double)rate, speechSec, longest * FrameSeconds, clippedRatio, speechDb, noiseDb, problems);
    }

    /// <summary>
    /// 带抗混叠的重采样（NAudio 的 WDL 重采样器）。线性插值从 48 kHz 降到 24 kHz 时，12 kHz 以上的成分（齿音、底噪）会折回到可听频段，
    /// 复刻时会被当成音色的一部分学进去。录音只处理一次，慢一点没关系。
    /// </summary>
    internal static float[] HighQualityResample(float[] mono, int from, int to)
    {
        var src = new ArraySampleProvider(mono, from);
        var rs = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(src, to);
        var output = new List<float>((int)((long)mono.Length * to / from) + 1024);
        var buf = new float[8192];
        int n;
        while ((n = rs.Read(buf, 0, buf.Length)) > 0) output.AddRange(buf.AsSpan(0, n).ToArray());
        return output.ToArray();
    }

    private sealed class ArraySampleProvider(float[] data, int rate) : NAudio.Wave.ISampleProvider
    {
        private int _pos;
        public NAudio.Wave.WaveFormat WaveFormat { get; } = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, data.Length - _pos);
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }

    /// <summary>分段录音时，相邻两段之间留的静音。</summary>
    public const double SegmentGapSeconds = 0.35;
    public const double MinSegmentSpeechSeconds = 1.5;

    /// <summary>一段录音有没有明显问题（没录到、破音、太小声、中间停太久）；没问题返回 null。</summary>
    public static string? SegmentProblem(float[] mono, int rate)
    {
        var r = Analyze(mono, rate);
        if (r.SpeechSeconds < MinSegmentSpeechSeconds) return T("这段几乎没录到声音，请再说一次");
        if (r.ClippedRatio > 0.001) return T("声音太大、有破音，请把麦克风音量调小一点或离远一点");
        if (r.SpeechDb < -35) return T("声音太小，请靠近麦克风或调大麦克风音量");
        if (r.LongestPauseSeconds > MaxPauseSeconds) return T("中间停顿了 {0} 秒，最长 {1} 秒，请连贯地读", r.LongestPauseSeconds.ToString("0.0"), MaxPauseSeconds);
        return null;
    }

    /// <summary>每段裁掉首尾静音后接起来（段间留一小段静音），段落之间换气、看下一段的时间不会算成“停顿太久”。</summary>
    public static float[] Join(IReadOnlyList<float[]> segments, int rate)
    {
        var gap = new float[(int)(rate * SegmentGapSeconds)];
        var all = new List<float>();
        foreach (var segment in segments)
        {
            var (start, end) = SpeechRange(segment, rate);
            if (all.Count > 0) all.AddRange(gap);
            all.AddRange(segment.AsSpan(start, end - start).ToArray());
        }
        return all.ToArray();
    }

    /// <summary>
    /// 分段录音的整体检查。底噪按每段原始录音（带着开头结尾的静音）估，取最安静的一段：
    /// 接起来的声音里几乎没有静音，直接估会把轻声说话当成噪声。
    /// </summary>
    public static VoiceSampleReport AnalyzeSegments(IReadOnlyList<float[]> segments, int rate)
    {
        var reports = segments.Select(s => Analyze(s, rate)).ToList();
        double speech = reports.Sum(r => r.SpeechSeconds);
        double total = Join(segments, rate).Length / (double)rate;
        double longest = reports.Count == 0 ? 0 : reports.Max(r => r.LongestPauseSeconds);
        double clipped = reports.Count == 0 ? 0 : reports.Max(r => r.ClippedRatio);
        double speechDb = reports.Count == 0 ? -120 : reports.Average(r => r.SpeechDb);
        double noiseDb = reports.Count == 0 ? -120 : reports.Min(r => r.NoiseDb);
        var problems = new List<string>();
        if (speech < MinSpeechSeconds) problems.Add(T("有效说话只有 {0} 秒，至少要 {1} 秒，请多读一段", speech.ToString("0.0"), MinSpeechSeconds));
        if (reports.Count > 0 && speechDb - noiseDb < 15) problems.Add(T("背景噪声比较大，请换个安静的地方再录"));
        return new VoiceSampleReport(total, speech, longest, clipped, speechDb, noiseDb, problems);
    }

    /// <summary>说话部分的目标音量（dBFS）。平台合成出来的音量跟着样本走，样本太轻队友听到的就小声。</summary>
    internal const double TargetSpeechDb = -20;

    /// <summary>把说话部分调到统一音量：最多放大 18 dB，峰值不超过 0.97（不削波）。</summary>
    internal static float[] NormalizeLevel(float[] mono, int rate)
    {
        var rms = FrameRms(mono, rate);
        var (speech, _) = Classify(rms);
        var frames = rms.Where((_, i) => speech[i]).ToArray();
        if (frames.Length == 0) return mono;
        double gain = Math.Pow(10, (TargetSpeechDb - Db(Math.Sqrt(frames.Average(r => r * r)))) / 20);
        float peak = mono.Max(s => Math.Abs(s));
        gain = Math.Min(Math.Min(gain, 8), 0.97 / Math.Max(peak, 1e-6f));
        return mono.Select(s => (float)(s * gain)).ToArray();
    }

    /// <summary>说话部分的范围（前后各留 0.2 秒）；没听出说话时返回整段。</summary>
    private static (int Start, int End) SpeechRange(float[] mono, int rate)
    {
        var (speech, _) = Classify(FrameRms(mono, rate));
        int win = Math.Max(1, (int)(rate * FrameSeconds));
        int first = Array.IndexOf(speech, true), last = Array.LastIndexOf(speech, true);
        if (first < 0) return (0, mono.Length);
        int pad = (int)(rate * 0.2);
        return (Math.Max(0, first * win - pad), Math.Min(mono.Length, (last + 1) * win + pad));
    }

    /// <summary>上传用的 WAV：裁掉首尾静音（前后各留 0.2 秒）、转成 24 kHz 单声道 16 位、音量调到统一水平，最长 60 秒。</summary>
    public static byte[] ToUploadWav(float[] mono, int rate)
    {
        var (start, end) = SpeechRange(mono, rate);
        end = Math.Min(end, start + (int)(rate * MaxSeconds));
        var cut = NormalizeLevel(mono.AsSpan(start, end - start).ToArray(), rate);
        float[] resampled = rate == UploadRate ? cut : HighQualityResample(cut, rate, UploadRate);

        using var ms = new MemoryStream();
        using (var w = new NAudio.Wave.WaveFileWriter(ms, new NAudio.Wave.WaveFormat(UploadRate, 16, 1)))
            w.Write(PcmConvert.FloatToPcm16(resampled));
        return ms.ToArray();
    }
}
