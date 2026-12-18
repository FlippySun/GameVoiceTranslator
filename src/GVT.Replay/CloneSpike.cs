using System.Diagnostics;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Quality;
using NAudio.Wave;

/// <summary>
/// clone：声音复刻实测（docs/research/voice-clone.md 第 8 节）。用一段本人录音在几个模型上各建一个复刻音色，
/// 合成同一组游戏英文，和现在的系统音色对比首包延迟、回识别词错误率，导出 WAV 给人耳盲听。花费不到 ¥0.5。
/// </summary>
static class CloneSpike
{
    /// <summary>测试句：开黑里常说的英文（长短、数字、专名都有）。</summary>
    private static readonly string[] Lines =
    {
        "Two on the left, second floor.",
        "He's cracked, push him now.",
        "I'm down, can you pick me up?",
        "Don't shoot, we're friendly.",
        "Sniper on the rooftop, north side.",
        "Wait for the chopper, then we exfil together.",
        "I've got the key, cover me while I open the door.",
        "One more left, he's behind the blue truck.",
        "Reloading, give me a second.",
        "We already looted that building, let's move.",
        "Three of them, two hundred meters east.",
        "Watch out, there's a claymore on the stairs.",
        "Nice shot, that was clean.",
        "I'm out of plates, does anyone have armor?",
        "Hold this corner, I'll flank from the right.",
        "They're pushing us from the bridge.",
        "Let's not fight them, we're just doing contracts.",
        "Grab the UAV, it's in the red box.",
        "My bad, I didn't see him there.",
        "Good game, guys. Same squad next round?",
        "Ping the boss when you see him.",
        "Throw a smoke before we cross the road.",
        "He's one shot, finish him.",
        "Follow me, I know a quiet way out.",
        "The exfil is at the stadium, ninety seconds left.",
        "Can you drop me some ammo?",
        "Enemy team is camping inside the hospital.",
        "Wow, that was close.",
        "I'm going to self revive, cover me.",
        "Patriot XMR is my favorite rifle.",
    };

    public static async Task<int> RunAsync(AppConfig cfg, string key, string wavPath, string[] models, string sampleLang, string outDir, bool keep, string baselineVoice)
    {
        // 1. 检查录音
        var (mono, rate) = Load(wavPath);
        var report = VoiceSample.Analyze(mono, rate);
        Console.WriteLine($"录音：{report.TotalSeconds:F1} 秒，有效说话 {report.SpeechSeconds:F1} 秒，最长停顿 {report.LongestPauseSeconds:F1} 秒，" +
                          $"说话 {report.SpeechDb:F0} dBFS，噪声 {report.NoiseDb:F0} dBFS（信噪比 {report.SnrDb:F0} dB），破音 {report.ClippedRatio:P2}");
        foreach (var p in report.Problems) Console.WriteLine("  ! " + p);
        var wav = VoiceSample.ToUploadWav(mono, rate);
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "sample-upload.wav"), wav);

        var custom = new VoiceCustomization(cfg.DashScope, key);
        var svc = new DashScopeServices(cfg.DashScope, key, new Glossary());
        var voices = new List<(string Label, TtsVoice Voice, string? CreatedId)>
        {
            ($"系统音色 {baselineVoice}", VoiceCatalog.Resolve(baselineVoice, 1.0, VoiceStyle.Standard, "", cfg.DashScope.TtsModel, "en"), null),
        };

        // 2. 每个模型各建一个复刻音色
        foreach (var model in models)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var r = await custom.CloneAsync(wav, "gvtspike", model, CancellationToken.None, sampleLang).ConfigureAwait(false);
                Console.WriteLine($"{model}：已创建 {r.VoiceId}（{sw.ElapsedMilliseconds} ms），等审核…");
                bool ok = await custom.WaitReadyAsync(r.VoiceId, TimeSpan.FromMinutes(3), CancellationToken.None, onStatus: s => Console.WriteLine("  状态：" + s)).ConfigureAwait(false);
                if (!ok) { Console.WriteLine($"{model}：审核没通过，跳过"); continue; }
                Console.WriteLine($"{model}：可以用了（共 {sw.Elapsed.TotalSeconds:F0} 秒）");
                voices.Add(($"复刻 {model}", new TtsVoice(model, r.VoiceId, 1.0, "en", null), r.VoiceId));
            }
            catch (Exception ex) { Console.WriteLine($"{model}：复刻失败 {ex.Message}"); }
        }

        // 3. 合成同一组句子，记首包延迟，回识别算词错误率
        var rows = new List<(string Label, double P50, double P95, double Wer)>();
        foreach (var (label, voice, _) in voices)
        {
            var dir = Path.Combine(outDir, Safe(label));
            Directory.CreateDirectory(dir);
            var firsts = new List<double>();
            var wers = new List<double>();
            for (int i = 0; i < Lines.Length; i++)
            {
                var samples = new List<float>();
                double? first = null;
                try
                {
                    await using var tts = svc.PrepareTts(voice);
                    var sw = Stopwatch.StartNew();
                    await tts.SpeakAsync(Lines[i], pcm => { first ??= sw.Elapsed.TotalMilliseconds; samples.AddRange(pcm); }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) { Console.WriteLine($"  {label} #{i + 1} 合成失败：{ex.Message}"); continue; }
                if (first is { } f) firsts.Add(f);
                var path = Path.Combine(dir, $"{i + 1:D2}.wav");
                using (var w = new WaveFileWriter(path, new WaveFormat(svc.TtsSampleRate, 16, 1))) w.Write(PcmConvert.FloatToPcm16(samples.ToArray()));
                var heard = await RecognizeAsync(svc, samples.ToArray(), svc.TtsSampleRate).ConfigureAwait(false);
                var wer = Regression.WordErrorRate(Lines[i], heard);
                wers.Add(wer);
                Console.WriteLine($"  {label} #{i + 1,2} 首包 {first:F0} ms  WER {wer:P0}  {Lines[i]}  →  {heard}");
            }
            firsts.Sort();
            rows.Add((label, Regression.Percentile(firsts, 0.5), Regression.Percentile(firsts, 0.95), wers.Count == 0 ? 1 : wers.Average()));
        }

        Console.WriteLine();
        Console.WriteLine("| 音色 | 首包 P50 | 首包 P95 | 回识别 WER |");
        Console.WriteLine("|---|---|---|---|");
        foreach (var r in rows) Console.WriteLine($"| {r.Label} | {r.P50:F0} ms | {r.P95:F0} ms | {r.Wer:P1} |");
        Console.WriteLine();
        Console.WriteLine("验收（见调研第 1 节）：首包 P50 比系统音色多不超过 100 ms；WER 高不超过 5 个百分点；再请自己和英语母语队友听 WAV，判断“听得懂、不别扭”。");
        Console.WriteLine($"WAV：{outDir}");

        // 4. 清理
        foreach (var (_, _, id) in voices.Where(v => v.CreatedId != null))
        {
            if (keep) { Console.WriteLine($"保留音色 {id}（以后不用了记得删）"); continue; }
            try { await custom.DeleteAsync(id!, CancellationToken.None).ConfigureAwait(false); Console.WriteLine($"已删除测试音色 {id}"); }
            catch (Exception ex) { Console.WriteLine($"删除 {id} 失败：{ex.Message}"); }
        }
        return 0;
    }

    private static async Task<string> RecognizeAsync(DashScopeServices svc, float[] audio, int rate)
    {
        try
        {
            var mono16 = rate == 16000 ? audio : new LinearResampler(rate, 16000, 1).Process(audio);
            await using var asr = svc.StartAsr(new AsrRequest("en", null));
            for (int i = 0; i < mono16.Length; i += 3200) asr.Push(mono16.AsSpan(i, Math.Min(3200, mono16.Length - i)));
            return (await asr.FinishAsync(CancellationToken.None).ConfigureAwait(false)).Trim();
        }
        catch (Exception ex) { return "<识别失败> " + ex.Message; }
    }

    private static (float[] Mono, int Rate) Load(string path)
    {
        using var reader = new AudioFileReader(path);
        int ch = reader.WaveFormat.Channels;
        var all = new List<float>();
        var buf = new float[reader.WaveFormat.SampleRate * ch];
        int n;
        while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            for (int i = 0; i + ch <= n; i += ch)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += buf[i + c];
                all.Add(s / ch);
            }
        return (all.ToArray(), reader.WaveFormat.SampleRate);
    }

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
}
