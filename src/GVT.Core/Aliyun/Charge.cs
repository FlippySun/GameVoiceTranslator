using GVT.Core.Config;

namespace GVT.Core.Aliyun;

public enum ServiceKind { Asr, Translate, Speech }

/// <summary>一次请求的用量（平台返回的数字；请求半路取消、平台来不及返回时是按已经发出去的内容估的）。</summary>
public readonly record struct Charge(ServiceKind Kind, string Model, double Seconds = 0, long InputTokens = 0, long OutputTokens = 0, long Chars = 0)
{
    public bool IsEmpty => Seconds <= 0 && InputTokens <= 0 && OutputTokens <= 0 && Chars <= 0;

    /// <summary>这个进程里所有请求的用量，不管从哪里发出（翻译、检查、试听、重听）：累计花费靠它，不会漏。</summary>
    public static event Action<Charge>? Any;

    internal static void Report(Charge c, Action<Charge>? own)
    {
        if (c.IsEmpty) return;
        own?.Invoke(c);
        Any?.Invoke(c);
    }
}

/// <summary>一个模型的单价（元）。平台按哪几项收费就填哪几项。</summary>
public sealed record ModelPrice(double PerSecond = 0, double PerMInputTokens = 0, double PerMOutputTokens = 0, double Per10kChars = 0)
{
    public bool ByTokens => PerMInputTokens > 0 || PerMOutputTokens > 0;

    public double Cost(Charge c) => c.Seconds * PerSecond + c.InputTokens / 1e6 * PerMInputTokens + c.OutputTokens / 1e6 * PerMOutputTokens + c.Chars / 1e4 * Per10kChars;
}

/// <summary>
/// 阿里云百炼的公开单价（华北2 北京，2026-12-22 核对：https://help.aliyun.com/zh/model-studio/model-pricing）。
/// 没算免费额度和活动折扣，所以只会比账单多，不会少。
/// </summary>
public static class Pricing
{
    /// <summary>按模型名的开头匹配，长的在前（qwen3-asr-flash-realtime 要先于 qwen3-asr-flash）。</summary>
    private static readonly (string Prefix, ModelPrice Price)[] Table = new (string, ModelPrice)[]
    {
        ("fun-asr-realtime", new(PerSecond: 0.00033)),
        ("fun-asr", new(PerSecond: 0.00022)),
        ("qwen3-asr-flash-realtime", new(PerSecond: 0.00033)),
        ("qwen3-asr-flash", new(PerSecond: 0.00022)),
        ("qwen-audio-3.1-asr-flash", new(PerMInputTokens: 0.8, PerMOutputTokens: 2.7)),
        ("qwen-audio-3.1-asr-flash-message", new(PerMInputTokens: 6, PerMOutputTokens: 4.5)),
        ("qwen-audio-3.1-asr-flash-streaming", new(PerMInputTokens: 6, PerMOutputTokens: 4.5)),

        ("qwen-flash", new(PerMInputTokens: 0.15, PerMOutputTokens: 1.5)),
        ("qwen3.7-flash", new(PerMInputTokens: 0.2, PerMOutputTokens: 0.8)),
        ("qwen3.8-flash", new(PerMInputTokens: 0.8, PerMOutputTokens: 2.7)),
        ("qwen-mt-flash", new(PerMInputTokens: 0.7, PerMOutputTokens: 1.95)),
        ("qwen-mt-lite", new(PerMInputTokens: 0.6, PerMOutputTokens: 1.6)),
        ("qwen-mt-plus", new(PerMInputTokens: 1.8, PerMOutputTokens: 5.4)),

        ("qwen-audio-3.1-tts-flash", new(PerMInputTokens: 1.5, PerMOutputTokens: 12)),
        ("qwen-audio-3.1-tts-plus", new(Per10kChars: 1.4)),
        ("qwen-audio-3.0-tts-flash", new(Per10kChars: 1)),
        ("cosyvoice-v3-flash", new(Per10kChars: 1)),
        ("cosyvoice-v3.5-flash", new(Per10kChars: 0.8)),
        ("cosyvoice-v3.5-plus", new(Per10kChars: 1.5)),
        ("qwen3-tts-flash-realtime", new(Per10kChars: 1)),
        ("qwen3-tts-flash", new(Per10kChars: 0.8)),
    }.OrderByDescending(x => x.Item1.Length).ToArray();

    /// <summary>表里没有的模型：按同类里偏贵的算，宁可高估。</summary>
    private static readonly ModelPrice OtherAsr = new(PerSecond: 0.00033, PerMInputTokens: 6, PerMOutputTokens: 4.5);
    private static readonly ModelPrice OtherTranslate = new(PerMInputTokens: 2, PerMOutputTokens: 8);
    private static readonly ModelPrice OtherSpeech = new(Per10kChars: 1.5);

    public static ModelPrice? Find(string model)
    {
        foreach (var (prefix, price) in Table)
            if (model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return price;
        return null;
    }

    public static ModelPrice For(ServiceKind kind, string model) => Find(model) ?? kind switch
    {
        ServiceKind.Asr => OtherAsr,
        ServiceKind.Translate => OtherTranslate,
        _ => OtherSpeech,
    };

    /// <summary>这次用量多少钱。配置里手写了单价的，按手写的算（例如有自己的折扣）。</summary>
    public static double Cost(Charge c, BudgetConfig budget)
    {
        var p = For(c.Kind, c.Model);
        switch (c.Kind)
        {
            case ServiceKind.Asr when c.InputTokens + c.OutputTokens > 0:
                p = p with { PerSecond = 0, PerMInputTokens = Or(budget.AsrYuanPerMInputTokens, p.PerMInputTokens), PerMOutputTokens = Or(budget.AsrYuanPerMOutputTokens, p.PerMOutputTokens) };
                break;
            case ServiceKind.Asr:
                p = p with { PerSecond = Or(budget.AsrYuanPerSecond, p.PerSecond) };
                break;
            case ServiceKind.Translate:
                p = p with { PerMInputTokens = Or(budget.MtYuanPerMInputTokens, p.PerMInputTokens), PerMOutputTokens = Or(budget.MtYuanPerMOutputTokens, p.PerMOutputTokens) };
                break;
            case ServiceKind.Speech when budget.TtsYuanPer10kChars > 0:
                p = new ModelPrice(Per10kChars: budget.TtsYuanPer10kChars);
                break;
        }
        return p.Cost(c);

        static double Or(double custom, double auto) => custom > 0 ? custom : auto;
    }
}
