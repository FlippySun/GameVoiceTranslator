using System.Collections.Concurrent;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using NAudio.Wave;

/// <summary>
/// 提前翻译能命中多少：按真实速度把录音推给识别，在“刚停下来一会儿”（接收）或“松键”（发送）那一刻记下中间结果，
/// 再和最终结果比，一致就说明那时提前开始翻译不会白做。
/// </summary>
static class SpecProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, string key, string dir, string prefix, int limit, int pauseMs, int parallel)
    {
        var files = Directory.GetFiles(dir, prefix + "*.wav").OrderBy(f => f).Take(limit).ToList();
        var hot = new Dictionary<bool, Dictionary<string, int>> { [true] = glossary.HotwordsFor(Direction.ZhToEn), [false] = glossary.HotwordsFor(Direction.EnToZh) };
        var rows = new ConcurrentBag<(string Name, bool Send, string Spec, string Final, double SpecAheadMs)>();
        var sem = new SemaphoreSlim(parallel);
        await Task.WhenAll(files.Select(f => Task.Run(async () =>
        {
            await sem.WaitAsync();
            try
            {
                var (send, pcm) = Load(f);
                if (pcm.Length < 3200) return;
                var model = send ? cfg.Send.AsrModel : cfg.Receive.AsrModel;
                var req = new AsrRequest(send ? "zh" : (Qwen3AsrRealtimeSession.Handles(model) ? null : "en")) { Model = model, Hotwords = model.StartsWith("fun-asr") ? hot[send] : null };
                await using var asr = DashScopeServices.StartAsr(cfg.DashScope, key, req);
                string partial = "";
                asr.Partial += t => partial = t;
                int speechEnd = SpeechEnd(pcm);
                int specAt = send ? pcm.Length : Math.Min(pcm.Length, speechEnd + pauseMs * 16);
                string? spec = null;
                const int chunk = 512;
                for (int i = 0; i < pcm.Length; i += chunk)
                {
                    int n = Math.Min(chunk, pcm.Length - i);
                    asr.Push(pcm.AsSpan(i, n));
                    if (spec == null && i + n >= specAt) spec = partial;
                    await Task.Delay(32);
                }
                spec ??= partial;
                var final = (await asr.FinishAsync(CancellationToken.None)).Trim();
                // 接收：从提前点到本来的句末（录音结尾）还剩多少毫秒
                rows.Add((Path.GetFileNameWithoutExtension(f), send, spec, final, (pcm.Length - specAt) / 16.0));
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}: {ex.Message}"); }
            finally { sem.Release(); }
        })));

        foreach (var send in new[] { false, true })
        {
            var rs = rows.Where(r => r.Send == send && !TranslationChannel.IsNoise(r.Final)).OrderBy(r => r.Name).ToList();
            if (rs.Count == 0) continue;
            int hit = rs.Count(r => Same(r.Spec, r.Final));
            Console.WriteLine($"\n== {(send ? "发送（松键时）" : $"接收（停顿 {pauseMs} ms 时）")}：{hit}/{rs.Count} 一致（{100.0 * hit / rs.Count:F0}%），平均提前 {rs.Average(r => r.SpecAheadMs):F0} ms");
            foreach (var r in rs.Where(r => !Same(r.Spec, r.Final)).Take(40))
                Console.WriteLine($"  {r.Name}\n    提前：{r.Spec}\n    最终：{r.Final}");
        }
        return 0;
    }

    /// <summary>只比字母、数字、汉字和问号（大小写、标点、停顿省略号不算）：问号要比，“You're down?” 和 “You're down.” 意思不一样。</summary>
    private static bool Same(string a, string b)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '?' or '？').Select(c => c == '？' ? '?' : c).ToArray());
        var na = Norm(a);
        return na.Length > 0 && na == Norm(b);
    }

    /// <summary>最后一个有声音的位置（32 ms 一帧，RMS 超过 0.01）。</summary>
    private static int SpeechEnd(float[] pcm)
    {
        for (int i = pcm.Length - 512; i >= 0; i -= 512)
        {
            double e = 0;
            for (int j = 0; j < 512; j++) e += pcm[i + j] * pcm[i + j];
            if (Math.Sqrt(e / 512) > 0.01) return i + 512;
        }
        return pcm.Length;
    }

    private static (bool Send, float[] Pcm) Load(string wav)
    {
        using var r = new WaveFileReader(wav);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var s = new float[n / 2];
        for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return (Path.GetFileName(wav).Contains("-send-"), s);
    }
}
