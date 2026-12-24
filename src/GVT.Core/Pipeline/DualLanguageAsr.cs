using GVT.Core.Aliyun;
using GVT.Core.Language;

namespace GVT.Core.Pipeline;

/// <summary>
/// 同一句话同时开两个识别：一个自动判断语种（结果、语种、中间结果都以它为准），一个指定队友主要说的语言。
/// 自动判断就是主要语言时直接用它，不等指定那一路；判断成别的语言时，再取指定那一路的结果（最多多等 1.5 秒），
/// 由 TranslationChannel.ResolveReceiveLanguageAsync 决定用哪个。两路并行，正常情况下不增加等待。
/// </summary>
public sealed class DualLanguageAsr : IAsrSession
{
    private readonly IAsrSession auto, forced;

    public DualLanguageAsr(IAsrSession auto, IAsrSession forced, string mainLanguage = "en")
    {
        this.auto = auto;
        this.forced = forced;
        MainLanguage = mainLanguage;
        forced.Partial += t => { ForcedPartial = t; ForcedPartialChanged?.Invoke(t); };
    }

    /// <summary>指定那一路的语种（队友主要说的语言）。</summary>
    public string MainLanguage { get; }
    public event Action<string>? Partial
    {
        add => auto.Partial += value;
        remove => auto.Partial -= value;
    }

    /// <summary>
    /// 指定语种那一路的中间结果。推测翻译用：自动判断那一路说话中途常把口音重的英文认成阿拉伯文、中文等，
    /// 最后多半还是用指定读法（见 ResolveReceiveLanguageAsync），这时按指定那一路的中间结果推测才可能对上。
    /// </summary>
    public string ForcedPartial { get; private set; } = "";
    public event Action<string>? ForcedPartialChanged;

    /// <summary>指定语种那一路的识别结果；自动判断就是主要语言时不取（null）。</summary>
    public string? ForcedText { get; private set; }
    public double AudioSeconds => auto.AudioSeconds;
    public float[] CapturedAudio => auto.CapturedAudio;
    public string? Language => auto.Language;

    public void Push(ReadOnlySpan<float> samples16k)
    {
        auto.Push(samples16k);
        forced.Push(samples16k);
    }

    public async Task<string> FinishAsync(CancellationToken ct)
    {
        Task<string> other;
        try { other = forced.FinishAsync(ct); }
        catch (Exception ex) { other = Task.FromException<string>(ex); }
        var text = await auto.FinishAsync(ct).ConfigureAwait(false);
        if (auto.Language is null || Lang.FromAsr(auto.Language) == MainLanguage)
        {
            _ = other.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return text;
        }
        try { ForcedText = (await other.WaitAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false)).Trim(); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn("指定语种识别那一路没有结果：" + ex.Message);
        }
        return text;
    }
    public void Abort()
    {
        auto.Abort();
        forced.Abort();
    }

    public async ValueTask DisposeAsync()
    {
        await auto.DisposeAsync().ConfigureAwait(false);
        await forced.DisposeAsync().ConfigureAwait(false);
    }
}
