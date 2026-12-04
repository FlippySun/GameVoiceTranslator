namespace GVT.Core.Speakers;

/// <summary>
/// Kaldi 兼容的 log-mel 滤波器组特征（和 kaldi-native-fbank / torchaudio.compliance.kaldi.fbank 的默认设置一致）：
/// 16 kHz，帧长 25 ms、帧移 10 ms，snip_edges，去直流、预加重 0.97、Povey 窗、512 点 FFT、功率谱，
/// 80 个梅尔滤波器（20 Hz ~ 8 kHz），取对数，不抖动。说话人声纹模型（3D-Speaker / WeSpeaker）用的就是它。
/// 输出后再减去整句均值（CMN）：音量整体大小只会让每一维多一个常数，减均值后就没有影响了。
/// </summary>
public sealed class Fbank
{
    public const int SampleRate = 16000;
    public const int FrameLength = 400;   // 25 ms
    public const int FrameShift = 160;    // 10 ms
    public const int FftSize = 512;
    public int NumBins { get; }

    private readonly float[] _window = new float[FrameLength];
    /// <summary>每个梅尔滤波器：起始 FFT 下标和权重。</summary>
    private readonly (int Start, float[] Weights)[] _banks;

    public Fbank(int numBins = 80, float lowFreq = 20, float highFreq = 0)
    {
        NumBins = numBins;
        for (int i = 0; i < FrameLength; i++)
            _window[i] = (float)Math.Pow(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FrameLength - 1)), 0.85);

        float nyquist = SampleRate / 2f;
        if (highFreq <= 0) highFreq += nyquist;
        int numFftBins = FftSize / 2;
        float binWidth = SampleRate / (float)FftSize;
        double melLow = Mel(lowFreq), melHigh = Mel(highFreq);
        double delta = (melHigh - melLow) / (numBins + 1);
        _banks = new (int, float[])[numBins];
        for (int b = 0; b < numBins; b++)
        {
            double left = melLow + b * delta, center = left + delta, right = center + delta;
            int first = -1, last = -1;
            var w = new float[numFftBins];
            for (int i = 0; i < numFftBins; i++)
            {
                double mel = Mel(binWidth * i);
                if (mel > left && mel < right)
                {
                    w[i] = (float)(mel <= center ? (mel - left) / (center - left) : (right - mel) / (right - center));
                    if (first < 0) first = i;
                    last = i;
                }
            }
            _banks[b] = first < 0 ? (0, Array.Empty<float>()) : (first, w[first..(last + 1)]);
        }
    }

    public static double Mel(double hz) => 1127.0 * Math.Log(1.0 + hz / 700.0);

    public static int FrameCount(int samples) => samples < FrameLength ? 0 : 1 + (samples - FrameLength) / FrameShift;

    /// <summary>计算特征，返回 [帧数, NumBins]（按行展开）。subtractMean：减去每一维的整句均值。</summary>
    public float[] Compute(ReadOnlySpan<float> samples16k, out int frames, bool subtractMean = true)
    {
        frames = FrameCount(samples16k.Length);
        var feats = new float[frames * NumBins];
        var re = new double[FftSize];
        var im = new double[FftSize];
        var power = new double[FftSize / 2 + 1];
        var frame = new double[FrameLength];
        for (int f = 0; f < frames; f++)
        {
            var src = samples16k.Slice(f * FrameShift, FrameLength);
            double mean = 0;
            for (int i = 0; i < FrameLength; i++) { frame[i] = src[i]; mean += src[i]; }
            mean /= FrameLength;
            for (int i = 0; i < FrameLength; i++) frame[i] -= mean;
            for (int i = FrameLength - 1; i > 0; i--) frame[i] -= 0.97 * frame[i - 1];
            frame[0] -= 0.97 * frame[0];
            Array.Clear(re);
            Array.Clear(im);
            for (int i = 0; i < FrameLength; i++) re[i] = frame[i] * _window[i];
            Fft(re, im);
            for (int i = 0; i <= FftSize / 2; i++) power[i] = re[i] * re[i] + im[i] * im[i];
            for (int b = 0; b < NumBins; b++)
            {
                var (start, w) = _banks[b];
                double e = 0;
                for (int k = 0; k < w.Length; k++) e += w[k] * power[start + k];
                feats[f * NumBins + b] = (float)Math.Log(Math.Max(e, 1.1920929e-07)); // Kaldi：能量下限取 float 的 epsilon
            }
        }
        if (subtractMean && frames > 0)
        {
            for (int b = 0; b < NumBins; b++)
            {
                double m = 0;
                for (int f = 0; f < frames; f++) m += feats[f * NumBins + b];
                m /= frames;
                for (int f = 0; f < frames; f++) feats[f * NumBins + b] -= (float)m;
            }
        }
        return feats;
    }

    /// <summary>原地基 2 复数 FFT（长度必须是 2 的幂）。</summary>
    internal static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
