using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using NAudio.Wave;

/// <summary>
/// 百炼实时同传模型（qwen3.8-livetranslate-flash-realtime）和现有流程比：按真实语速回放队友录音，量“说完 → 出第一声中文”。
///   GVT.Replay live --dir <wav目录> [--model m] [--out live.tsv] [--no-terms 不带术语表]
/// 现有流程用同一目录跑：GVT.Replay run <目录> --dir en2zh --vad。
/// </summary>
internal static class LiveProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, string key, string dir, string model, string outPath, bool terms)
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        using var vad = VoiceDetectorFactory.Create(cfg.Vad, root ?? AppContext.BaseDirectory, Console.WriteLine);
        var phrases = glossary.TermsFor(Direction.EnToZh).Where(_ => terms).GroupBy(t => t.Source, StringComparer.OrdinalIgnoreCase)
            .Take(1000).ToDictionary(g => g.Key, g => g.First().Target);
        Console.WriteLine($"模型 {model}，术语 {phrases.Count} 条，语音检测 {vad.Name}");

        var sb = new StringBuilder("file\tfirst_audio_ms\ttext_done_ms\ttranslation\tsource\n");
        var latencies = new List<double>();
        foreach (var file in Directory.GetFiles(dir, "*.wav").OrderBy(f => f))
        {
            using var reader = new AudioFileReader(file);
            var pcm = new float[reader.Length / 4];
            int n = reader.Read(pcm, 0, pcm.Length);
            var padded = new float[4800].Concat(pcm.Take(n)).Concat(new float[16000 * 3]).ToArray();
            vad.Reset();
            int speechEnd = 0;
            for (int off = 0; off + 512 <= padded.Length; off += 512)
                if (vad.Process(padded.AsSpan(off, 512)) >= cfg.Vad.EndThreshold) speechEnd = off + 512;

            try
            {
                var r = await TranslateAsync(cfg.DashScope, key, model, padded, phrases);
                var endMs = speechEnd / 16.0;
                double? first = r.FirstAudioMs - endMs, done = r.TextDoneMs - endMs;
                if (first != null) latencies.Add(first.Value);
                sb.AppendLine(string.Join('\t', Path.GetFileName(file), first?.ToString("F0"), done?.ToString("F0"), Clean(r.Translation), Clean(r.Source)));
                Console.WriteLine($"{Path.GetFileName(file)}: 出声 {first:F0} ms  {r.Source} → {r.Translation}");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"{Path.GetFileName(file)}\t\t\t<错误 {Clean(ex.Message)}>\t");
                Console.WriteLine($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
        latencies.Sort();
        if (latencies.Count > 0)
            Console.WriteLine($"说完→出第一声（毫秒）：{latencies.Count} 段，50% {latencies[latencies.Count / 2]:F0}  90% {latencies[latencies.Count * 9 / 10]:F0}");
        return 0;
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private sealed record Result(double? FirstAudioMs, double? TextDoneMs, string Translation, string Source);

    private static async Task<Result> TranslateAsync(DashScopeConfig cfg, string key, string model, float[] pcm, Dictionary<string, string> phrases)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var clock = new Stopwatch();
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        double? firstAudio = null, textDone = null;
        var translation = new StringBuilder();
        var source = new StringBuilder();

        await using var ws = await DashScopeSocket.ConnectAsync(Qwen3AsrRealtimeSession.RealtimeUrl(cfg, model), key, cts.Token, [("OpenAI-Beta", "realtime=v1")]);
        ws.JsonMessage += msg =>
        {
            var type = msg.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            string? Str(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            switch (type)
            {
                case "session.updated": updated.TrySetResult(); break;
                case "session.finished": finished.TrySetResult(); break;
                case "error":
                    var err = msg.TryGetProperty("error", out var e) ? e.ToString() : msg.ToString();
                    updated.TrySetException(new DashScopeException(err));
                    finished.TrySetException(new DashScopeException(err));
                    break;
                case "response.audio.delta":
                    if (firstAudio == null && Str("delta") is { } b64 && Audible(Convert.FromBase64String(b64))) firstAudio = clock.Elapsed.TotalMilliseconds;
                    break;
                case "response.audio_transcript.done":
                case "response.text.done":
                    lock (translation)
                    {
                        translation.Append(Str("transcript") ?? Str("text") ?? "");
                        textDone = clock.Elapsed.TotalMilliseconds;
                    }
                    break;
                case "conversation.item.input_audio_transcription.completed":
                    lock (source) source.Append(Str("transcript") ?? "").Append(' ');
                    break;
            }
        };
        ws.Closed += ex =>
        {
            var error = new DashScopeException("连接已断开" + (ex != null ? "：" + ex.Message : ""));
            updated.TrySetException(error);
            finished.TrySetException(error);
        };

        await ws.SendJsonAsync(new
        {
            type = "session.update",
            session = new
            {
                output_modalities = new[] { "text", "audio" },
                translation = new { language = "zh", corpus = new { phrases } },
            },
        }, cts.Token);
        await updated.Task.WaitAsync(cts.Token);

        clock.Start();
        for (int off = 0; off < pcm.Length; off += 1600)
        {
            var chunk = pcm.AsSpan(off, Math.Min(1600, pcm.Length - off)).ToArray();
            await ws.SendJsonAsync(new { type = "input_audio_buffer.append", audio = Convert.ToBase64String(PcmConvert.FloatToPcm16(chunk)) }, cts.Token);
            var due = (off + 1600) / 16.0 - clock.Elapsed.TotalMilliseconds;
            if (due > 0) await Task.Delay((int)due, cts.Token);
        }
        await ws.SendJsonAsync(new { type = "session.finish" }, cts.Token);
        await finished.Task.WaitAsync(cts.Token);
        return new Result(firstAudio, textDone, translation.ToString().Trim(), source.ToString().Trim());
    }

    private static bool Audible(byte[] pcm16)
    {
        double sum = 0;
        int count = pcm16.Length / 2;
        for (int i = 0; i < count; i++)
        {
            var v = BitConverter.ToInt16(pcm16, i * 2) / 32768.0;
            sum += v * v;
        }
        return count > 0 && 10 * Math.Log10(sum / count + 1e-10) > -50;
    }
}
