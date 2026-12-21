using System.Diagnostics;

namespace GVT.Core.Pipeline;

/// <summary>松开“按住说话”键时，这次按键算什么。</summary>
public enum PushToTalkRelease
{
    /// <summary>按住说了话：照常翻译发出。</summary>
    Speech,
    /// <summary>只是点了一下（太短，不可能说完一个字）：丢掉这段录音。</summary>
    Tap,
    /// <summary>快速点了两下：取消刚说的那句。</summary>
    DoubleTap,
}

/// <summary>
/// 区分“按住说话”和“点一下 / 双击”。真实录音里能识别出字的按键最短也按住了约 0.3 秒，
/// 比 TapMaxMs 短的只是点击；第一下松开后 DoubleTapGapMs 内又点了一下就是双击。
/// </summary>
public sealed class PushToTalkTaps
{
    public int TapMaxMs { get; init; } = 250;
    public int DoubleTapGapMs { get; init; } = 450;
    /// <summary>当前时间（毫秒，测试可替换）。</summary>
    public Func<double> NowMs { get; init; } = () => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private double _downAt;
    private double _lastTapUpAt = double.NaN;
    private bool _afterTap;

    public void Down()
    {
        var now = NowMs();
        _afterTap = !double.IsNaN(_lastTapUpAt) && now - _lastTapUpAt <= DoubleTapGapMs;
        _downAt = now;
    }

    public PushToTalkRelease Up()
    {
        var now = NowMs();
        if (now - _downAt > TapMaxMs)
        {
            _lastTapUpAt = double.NaN;
            return PushToTalkRelease.Speech;
        }
        if (_afterTap)
        {
            _lastTapUpAt = double.NaN; // 第三下不再算双击
            return PushToTalkRelease.DoubleTap;
        }
        _lastTapUpAt = now;
        return PushToTalkRelease.Tap;
    }
}
