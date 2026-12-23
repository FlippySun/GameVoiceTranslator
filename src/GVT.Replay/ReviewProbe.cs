using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

/// <summary>
/// 用真实录音跑一遍赛后复盘的挑选（只读，不写反馈）：
///   GVT.Replay review                 最近一局带录音的
///   GVT.Replay review --session &lt;latency-*.csv&gt;
///   GVT.Replay review --sample 20     随机抽查（打印两次识别不一样的比例）
///   加 --model &lt;离线识别模型&gt; 换模型对比，--out &lt;文件&gt; 把每段两次识别的结果写出来
/// </summary>
internal static class ReviewProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, ISpeechServices services, string? sessionCsv, int sample, string model, string? outFile)
    {
        var logs = Log.LogDirectory;
        var recordings = new HistoryLog.RecordingIndex(Path.Combine(logs, "utterances"));
        List<ReviewClip> clips;
        if (sample > 0) clips = SessionReview.Sample(logs, sample, new Random(1), new HashSet<string>());
        else
        {
            var session = sessionCsv != null
                ? new HistorySession("", sessionCsv, HistoryLog.ParseStamp(Path.GetFileNameWithoutExtension(sessionCsv)["latency-".Length..])!.Value, default, 0, 0)
                : HistoryLog.ListSessions(logs).First(s => SessionReview.FromSession(HistoryLog.Load(s.FilePath), s.Start, s.Session, recordings).Count >= 30);
            clips = SessionReview.FromSession(HistoryLog.Load(session.FilePath), session.Start, session.Session, recordings);
            Console.WriteLine($"局 {Path.GetFileName(session.FilePath)}");
        }
        Console.WriteLine($"{model}：{clips.Count} 段录音，{clips.Sum(c => c.Seconds) / 60:F1} 分钟，预计 ¥{SessionReview.EstimateYuan(clips, model):F3}");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var offline = await SessionReview.RecognizeAsync(clips, async (clip, audio, ct) =>
        {
            await using var asr = services.StartAsr(new AsrRequest(SessionReview.LanguageHint(clip)) { Model = model });
            asr.Push(audio);
            return (await asr.FinishAsync(ct)).Trim();
        }, null, CancellationToken.None, perMinute: SessionReview.PerMinute(model));
        Console.WriteLine($"重听完成：{offline.Count}/{clips.Count} 段，{watch.Elapsed.TotalSeconds:F0} 秒");
        if (outFile != null)
            File.WriteAllLines(outFile, clips.Where(c => offline.ContainsKey(c.AudioPath))
                .Select(c => $"{c.FileName}\t{c.Recognized}\t{offline[c.AudioPath].ReplaceLineEndings(" ")}"));

        int differ = clips.Count(c => offline.TryGetValue(c.AudioPath, out var o) && SessionReview.Difference(c.Recognized, o) >= 0.2);
        Console.WriteLine($"两次识别差别明显的：{differ} 段（{(clips.Count == 0 ? 0 : 100.0 * differ / clips.Count):F0}%）");
        var picked = SessionReview.Pick(clips, offline, _ => false);
        Console.WriteLine($"挑出 {picked.Count} 句：");
        foreach (var p in picked)
            Console.WriteLine($"  [{p.Clip.Channel} {p.Score:F2} {p.Clip.Outcome}] {p.Clip.Recognized}\n      重听：{p.Offline}");
        return 0;
    }
}
