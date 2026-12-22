using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Setup;

/// <summary>开始前实际试用各个模型发现的一个问题。What 是出问题的环节（全部环节都一样时为空）。</summary>
public sealed record ServiceProblem(string What, FailureKind Kind, string Title, string Detail)
{
    /// <summary>开始了也一定用不了：不让开始。其余的可以选择仍然开始。</summary>
    public bool Blocking => Kind is FailureKind.KeyInvalid or FailureKind.Arrears;
}

/// <summary>
/// 开始翻译前真的用一遍：按当前设置，把识别、翻译、合成各发一个最短的请求。只看 Key 存没存是查不出
/// 填错、欠费、没开通、免费额度用完、复刻的声音被删了这些情况的。几个请求同时发，约一秒，总共不到一分钱。
/// </summary>
public static class ServiceCheck
{
    public static async Task<List<ServiceProblem>> RunAsync(ISpeechServices services, AppConfig cfg, UsageMeter? usage, CancellationToken ct, int timeoutMs = 8000)
    {
        string sendAsr = Model(cfg.Send.AsrModel, cfg), recvAsr = Model(cfg.Receive.AsrModel, cfg);
        var sendVoice = cfg.Send.ToTts(cfg.DashScope.TtsModel);
        var recvVoice = cfg.Receive.ToTts(cfg.DashScope.TtsModel);
        var steps = new List<(string What, Func<CancellationToken, Task> Run)>
        {
            (T("翻译"), async t =>
            {
                var r = await services.Translator.TranslateAsync("你好", Direction.ZhToEn, [], t).ConfigureAwait(false);
                usage?.AddMt(r.InputTokens, r.OutputTokens);
            }),
            (T("识别我的中文"), t => TryAsrAsync(services, sendAsr, cfg.Send.AsrLanguageHint, usage, t)),
            (T("英文译音"), t => TryTtsAsync(services, sendVoice, "Hi.", usage, t)),
            (T("中文播报"), t => TryTtsAsync(services, recvVoice, "你好。", usage, t)),
        };
        if (recvAsr != sendAsr) steps.Add((T("识别队友的英文"), t => TryAsrAsync(services, recvAsr, null, usage, t)));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var results = await Task.WhenAll(steps.Select(async s =>
        {
            try
            {
                // 有的步骤不一定听取消，到时间就不等了
                await Task.Run(() => s.Run(cts.Token), cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                return (s.What, Kind: FailureKind.None, Error: (Exception?)null);
            }
            catch (Exception ex) { return (s.What, Kind: ServiceFailure.Classify(ex), Error: ex); }
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        foreach (var r in results.Where(r => r.Error != null)) Log.Warn($"开始前检查 · {r.What}：{r.Kind} {r.Error!.Message}");
        return Summarize(results.Select(r => (r.What, r.Kind, r.Error?.Message ?? "")).ToList());
    }

    /// <summary>同一个原因只列一条；限流会自己恢复，不算问题。</summary>
    public static List<ServiceProblem> Summarize(IReadOnlyList<(string What, FailureKind Kind, string Message)> results)
    {
        var list = new List<ServiceProblem>();
        foreach (var g in results.Where(r => r.Kind is not (FailureKind.None or FailureKind.RateLimit or FailureKind.Other)).GroupBy(r => r.Kind))
        {
            // Key 无效、欠费、断网是整体的问题，不用说是哪个环节
            bool all = g.Key is FailureKind.KeyInvalid or FailureKind.Arrears or FailureKind.Network || g.Count() == results.Count;
            var what = all ? "" : string.Join(T("、"), g.Select(r => r.What));
            list.Add(new(what, g.Key, ServiceFailure.Title(g.Key) + (what == "" ? "" : T("（{0}）", what)), ServiceFailure.Advice(g.Key)));
        }
        foreach (var r in results.Where(r => r.Kind == FailureKind.Other))
            list.Add(new(r.What, r.Kind, T("“{0}”现在用不了", r.What),
                T("可以换一个模型或音色再试；用的是“我的声音”的话，可能已经在阿里云上被删除，需要重新复刻。") + "\n" + Shorten(r.Message)));
        // 有整体问题时，其余环节的报错多半是它引起的
        if (list.Any(p => p.Blocking)) list.RemoveAll(p => !p.Blocking);
        return list.OrderByDescending(p => p.Blocking).ToList();
    }

    private static string Shorten(string s) => s.Length > 160 ? s[..160] + "…" : s;

    private static string Model(string? m, AppConfig cfg) => string.IsNullOrWhiteSpace(m) ? cfg.DashScope.AsrModel : m;

    private static async Task TryAsrAsync(ISpeechServices services, string model, string? hint, UsageMeter? usage, CancellationToken ct)
    {
        await using var asr = services.StartAsr(new AsrRequest(hint) { Model = model });
        asr.Push(new float[16000 / 2]);
        await asr.FinishAsync(ct).ConfigureAwait(false);
        var (i, o) = asr.Tokens;
        if (i + o > 0) usage?.AddAsrTokens(i, o); else usage?.AddAsr(asr.AudioSeconds);
    }

    private static async Task TryTtsAsync(ISpeechServices services, TtsVoice voice, string text, UsageMeter? usage, CancellationToken ct)
    {
        await using var tts = services.PrepareTts(voice);
        bool any = false;
        int chars = await tts.SpeakAsync(text, _ => any = true, ct).ConfigureAwait(false);
        usage?.AddTts(chars > 0 ? chars : TextUtil.TtsChars(text));
        if (!any) throw new DashScopeException("没有返回声音");
    }
}
