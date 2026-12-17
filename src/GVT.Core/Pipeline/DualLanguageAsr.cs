using GVT.Core.Aliyun;

namespace GVT.Core.Pipeline;

/// <summary>
/// 同一句话同时开两个识别：一个自动判断语种（结果、语种、中间结果都以它为准），一个指定英文。
/// 自动判断说是英文时直接用它，不等英文那一路；说是中文或别的语言时，再取英文那一路的结果（最多多等 1.5 秒），
/// 由 TranslationChannel.ResolveReceiveLanguageAsync 决定用哪个。两路并行，正常情况下不增加等待。
/// </summary>
public sealed class DualLanguageAsr : IAsrSession
{
    private readonly IAsrSession auto, english;

    public DualLanguageAsr(IAsrSession auto, IAsrSession english)
    {
        this.auto = auto;
        this.english = english;
        english.Partial += t => { EnglishPartial = t; EnglishPartialChanged?.Invoke(t); };
    }

    public event Action<string>? Partial
    {
        add => auto.Partial += value;
        remove => auto.Partial -= value;
    }

    /// <summary>
    /// 指定英文那一路的中间结果。推测翻译用：自动判断那一路说话中途常把口音重的英文认成阿拉伯文、中文等，
    /// 最后多半还是用英文读法（见 ResolveReceiveLanguageAsync），这时按英文那一路的中间结果推测才可能对上。
    /// </summary>
    public string EnglishPartial { get; private set; } = "";
    public event Action<string>? EnglishPartialChanged;

    /// <summary>指定英文那一路的识别结果；自动判断是英文时不取（null）。</summary>
    public string? EnglishText { get; private set; }

    public double AudioSeconds => auto.AudioSeconds;
    public float[] CapturedAudio => auto.CapturedAudio;
    public string? Language => auto.Language;
    public (int Input, int Output) Tokens => (auto.Tokens.Input + english.Tokens.Input, auto.Tokens.Output + english.Tokens.Output);

    public void Push(ReadOnlySpan<float> samples16k)
    {
        auto.Push(samples16k);
        english.Push(samples16k);
    }

    public async Task<string> FinishAsync(CancellationToken ct)
    {
        Task<string> en;
        try { en = english.FinishAsync(ct); }
        catch (Exception ex) { en = Task.FromException<string>(ex); }
        var text = await auto.FinishAsync(ct).ConfigureAwait(false);
        if (auto.Language is null or "en")
        {
            _ = en.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return text;
        }
        try { EnglishText = (await en.WaitAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false)).Trim(); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn("英文识别那一路没有结果：" + ex.Message);
        }
        return text;
    }

    public void Abort()
    {
        auto.Abort();
        english.Abort();
    }

    public async ValueTask DisposeAsync()
    {
        await auto.DisposeAsync().ConfigureAwait(false);
        await english.DisposeAsync().ConfigureAwait(false);
    }
}
