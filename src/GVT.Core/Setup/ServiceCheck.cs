using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Language;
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
    public static async Task<List<ServiceProblem>> RunAsync(ISpeechServices services, AppConfig cfg, CancellationToken ct, int timeoutMs = 8000)
    {
        string sendAsr = Model(cfg.Send.AsrModel, cfg), recvAsr = Model(cfg.Receive.AsrModel, cfg);
        var languages = cfg.Languages;
        var steps = new List<(string What, Func<CancellationToken, Task> Run)>
        {
            (T("识别我说的话"), t => TryAsrAsync(services, sendAsr, languages.Speak, t)),
        };
        // 语种相同的方向不翻译、不合成，就不用试
        var translate = !languages.SendsOriginalVoice ? languages.Outgoing : languages.Incoming;
        if (translate.From != translate.To)
            steps.Insert(0, (T("翻译"), t => services.Translator.TranslateAsync(Lang.Get(translate.From).Sample, translate, [], t)));
        if (!languages.SendsOriginalVoice)
        {
            var sendVoice = cfg.Send.ToTts(cfg.DashScope.TtsModel, languages.Send);
            steps.Add((T("给队友的译音"), t => TryTtsAsync(services, sendVoice, Lang.Get(languages.Send).Sample, t)));
        }
        if (languages.Mate != languages.Hear)
        {
            var recvVoice = cfg.Receive.ToTts(cfg.DashScope.TtsModel, languages.Hear);
            steps.Add((T("给我的播报"), t => TryTtsAsync(services, recvVoice, Lang.Get(languages.Hear).Sample, t)));
        }
        if (recvAsr != sendAsr) steps.Add((T("识别队友说的话"), t => TryAsrAsync(services, recvAsr, null, t)));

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
                T("请换一个模型或音色重试。个人音色可能已在阿里云删除，需重新录制。") + "\n" + Shorten(r.Message)));
        // 有整体问题时，其余环节的报错多半是它引起的
        if (list.Any(p => p.Blocking)) list.RemoveAll(p => !p.Blocking);
        return list.OrderByDescending(p => p.Blocking).ToList();
    }

    private static string Shorten(string s) => s.Length > 160 ? s[..160] + "…" : s;

    private static string Model(string? m, AppConfig cfg) => string.IsNullOrWhiteSpace(m) ? cfg.DashScope.AsrModel : m;

    private static async Task TryAsrAsync(ISpeechServices services, string model, string? hint, CancellationToken ct)
    {
        await using var asr = services.StartAsr(new AsrRequest(hint) { Model = model });
        asr.Push(new float[16000 / 2]);
        await asr.FinishAsync(ct).ConfigureAwait(false);
    }

    private static async Task TryTtsAsync(ISpeechServices services, TtsVoice voice, string text, CancellationToken ct)
    {
        await using var tts = services.PrepareTts(voice);
        bool any = false;
        await tts.SpeakAsync(text, _ => any = true, ct).ConfigureAwait(false);
        if (!any) throw new DashScopeException("没有返回声音");
    }
}
