using System.Diagnostics;
using GVT.Core;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using NAudio.Wave;

/// <summary>
/// 用本机录下的“按住说话”录音量“说完到松键”有多久（录音末尾的静音就是这段时间）。只在本机算，不联网。
/// 加 --asr N：抽 N 段按真实语速回放给识别（花几分钱），看松键那一刻的中间结果和最终结果是否相同、松键后多久出最终结果。
///   GVT.Replay release [--base <含 models 的目录>] [--asr 120]
/// </summary>
internal static class ReleaseProbe
{
    public static async Task<int> RunAsync(string[] args, AppConfig app, Func<IReadOnlyDictionary<string, int>> hotwords, Func<string> key)
    {
        var dir = Path.Combine(Log.LogDirectory, "utterances");
        var cfg = new VadConfig();
        using var vad = VoiceDetectorFactory.Create(cfg, args.SkipWhile(a => a != "--base").Skip(1).FirstOrDefault() ?? AppContext.BaseDirectory, Console.WriteLine);
        Console.WriteLine($"语音检测：{vad.Name}");

        var tails = new List<int>();
        int midPauses = 0, total = 0;
        foreach (var f in Directory.EnumerateFiles(dir, "*-send-*.wav").Order())
        {
            var txt = Path.ChangeExtension(f, ".txt");
            if (!File.Exists(txt) || !File.ReadAllText(txt).Any(TextUtil.IsCjk)) continue;
            using var reader = new AudioFileReader(f);
            var pcm = new float[reader.Length / 4];
            int n = reader.Read(pcm, 0, pcm.Length);

            vad.Reset();
            var speech = new List<bool>();
            var frame = new float[512];
            for (int start = 0; start + 512 <= n; start += 512)
            {
                Array.Copy(pcm, start, frame, 0, 512);
                speech.Add(vad.Process(frame) >= cfg.EndThreshold);
            }
            int last = speech.LastIndexOf(true);
            if (last < 0) continue;
            total++;
            tails.Add((speech.Count - 1 - last) * 32);
            // 中间停顿过 200 毫秒以上（推测翻译会在那里多发一次）
            int silent = 0;
            bool started = false, paused = false;
            for (int i = 0; i <= last; i++)
            {
                if (speech[i]) { if (started && silent >= 6) paused = true; started = true; silent = 0; }
                else silent++;
            }
            if (paused) midPauses++;
        }

        tails.Sort();
        if (tails.Count == 0) { Console.WriteLine("没有可用的录音"); return 1; }
        int At(double q) => tails[Math.Min(tails.Count - 1, (int)(tails.Count * q))];
        Console.WriteLine($"按住说话 {total} 句");
        Console.WriteLine($"说完到松键（毫秒）：10% {At(0.1)}  25% {At(0.25)}  50% {At(0.5)}  75% {At(0.75)}  90% {At(0.9)}");
        foreach (var t in new[] { 100, 200, 300, 500 })
            Console.WriteLine($"  超过 {t} 毫秒：{tails.Count(x => x >= t) * 100.0 / tails.Count:F0}%");
        Console.WriteLine($"中间停顿超过约 0.2 秒的句子：{midPauses * 100.0 / total:F0}%");
        var at = Array.IndexOf(args, "--asr");
        if (at >= 0 && at + 1 < args.Length) await ReplayAsync(dir, app, hotwords(), key(), int.Parse(args[at + 1]));
        return 0;
    }

    private static async Task ReplayAsync(string dir, AppConfig app, IReadOnlyDictionary<string, int> hotwords, string key, int count)
    {
        var rnd = new Random(1);
        var clips = Directory.EnumerateFiles(dir, "*-send-*.wav").Order()
            .Where(f => File.Exists(Path.ChangeExtension(f, ".txt")) && File.ReadAllText(Path.ChangeExtension(f, ".txt")).Any(TextUtil.IsCjk))
            .OrderBy(_ => rnd.Next()).Take(count).ToList();
        var results = new List<(bool Same, double FinalMs)>();
        var gate = new SemaphoreSlim(4);
        await Task.WhenAll(clips.Select(async f =>
        {
            await gate.WaitAsync();
            try
            {
                using var reader = new AudioFileReader(f);
                var pcm = new float[reader.Length / 4];
                int n = reader.Read(pcm, 0, pcm.Length);
                await using var s = DashScopeServices.StartAsr(app.DashScope, key,
                    new AsrRequest(app.Send.AsrLanguageHint) { Model = app.Send.AsrModel, Hotwords = hotwords }, _ => { });
                var partial = "";
                s.Partial += t => partial = t;
                var clock = Stopwatch.StartNew();
                for (int off = 0; off < n; off += 1600)
                {
                    s.Push(pcm.AsSpan(off, Math.Min(1600, n - off)));
                    // 按真实语速推：推到第几秒就等到第几秒
                    var due = (off + 1600) / 16.0 - clock.Elapsed.TotalMilliseconds;
                    if (due > 0) await Task.Delay((int)due);
                }
                var released = partial;
                clock.Restart();
                var final = (await s.FinishAsync(CancellationToken.None)).Trim();
                var ms = clock.Elapsed.TotalMilliseconds;
                if (final.Length > 0) lock (results) results.Add((TranslationChannel.SameText(released, final), ms));
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}：{ex.Message}"); }
            finally { gate.Release(); }
        }));
        if (results.Count == 0) return;
        var waits = results.Select(r => r.FinalMs).Order().ToList();
        Console.WriteLine($"回放 {results.Count} 段：松键那一刻的中间结果和最终结果相同 {results.Count(r => r.Same) * 100.0 / results.Count:F0}%；"
            + $"松键后出最终结果（毫秒）50% {waits[waits.Count / 2]:F0}  75% {waits[waits.Count * 3 / 4]:F0}");
        // 最好情况下每句能省的时间：松键就开始翻、文字对上的句子省掉识别收尾这段
        var saved = results.Select(r => r.Same ? r.FinalMs : 0).Order().ToList();
        Console.WriteLine($"松键就开始翻译，每句能省（毫秒）：50% {saved[saved.Count / 2]:F0}  75% {saved[saved.Count * 3 / 4]:F0}  平均 {saved.Average():F0}");
    }
}
