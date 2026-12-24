namespace GVT.Core.Audio;

/// <summary>
/// 把按住说原声的声音“拉平”：轻的字和句尾提起来，特别响的压一点，再整体对齐到译音的音量。
/// 游戏的开放麦克风按音量决定发不发，人说长句时越往后越轻，只整体放大的话后半句会低于门限、队友听不到。
/// </summary>
public sealed class VoiceLeveler
{
    private const float Silence = 0.0018f; // -55 dBFS 以下当作没在说话，不额外提（免得把底噪抬起来）
    private const float Ratio = 0.85f;     // 离平时说话音量差 X dB，补回其中的八成半
    private const float MinBoost = 0.5f;   // 最多压 6 dB
    private const float MaxBoost = 6f;     // 最多提 15 dB
    private const float Makeup = 1.35f;    // 按最近的峰值算增益会让整体偏低约 2.5 dB，这里补回来

    private float _envelope; // 最近的音量（线性 RMS）：变响立刻跟上，变轻慢慢回落
    private float _gain;     // 0 = 刚开始按住

    /// <summary>每次按住开始时调用。</summary>
    public void Reset() => (_envelope, _gain) = (0f, 0f);

    /// <param name="speechRms">这个麦克风平时说话部分的音量。</param>
    /// <param name="match">平时说话的音量乘多少倍等于译音的音量。</param>
    public float[] Process(ReadOnlySpan<float> interleaved, int channels, int rate, float speechRms, float match)
    {
        var output = interleaved.ToArray();
        int frames = output.Length / channels, block = Math.Max(1, rate / 200); // 5 ms 一段
        for (int start = 0; start < frames; start += block)
        {
            int n = Math.Min(block, frames - start);
            double sum = 0;
            for (int i = start * channels; i < (start + n) * channels; i++) sum += output[i] * output[i];
            float rms = (float)Math.Sqrt(sum / (n * channels));
            float seconds = n / (float)rate;
            _envelope = rms >= _envelope ? rms : rms + (_envelope - rms) * MathF.Exp(-seconds / 0.07f);

            float boost = _envelope < Silence ? 1f
                : Math.Clamp(MathF.Pow(speechRms / _envelope, Ratio), MinBoost, MaxBoost);
            float wanted = match * boost * Makeup;
            // 变响要马上收住，提升则慢一点，避免忽大忽小
            float next = _gain == 0f || wanted < _gain ? wanted : _gain + (wanted - _gain) * (1f - MathF.Exp(-seconds / 0.04f));
            float from = _gain == 0f ? next : _gain;
            for (int f = 0; f < n; f++)
            {
                float g = from + (next - from) * (f + 1) / n;
                for (int c = 0; c < channels; c++) output[(start + f) * channels + c] *= g;
            }
            _gain = next;
        }
        return output;
    }
}
