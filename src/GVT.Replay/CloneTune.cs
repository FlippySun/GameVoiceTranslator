using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Speakers;
using NAudio.Wave;

/// <summary>
/// clone-tune：“我的声音”说英文时的两个问题——短句中式口音重、长句音色走样——逐项对比各种合成方式和录音样本。
///
///   clone-tune &lt;utterances 目录&gt; --ref 20261128,20261206 --voices 名字=voiceId@model;... --samples 名字=规格@model;...
///             --synths plain,hint,... [--sets short,long] [--no-judge] [--out 目录]
///
/// 样本规格：日期+日期:挑法:秒数，挑法 = long（最长最干净的几句）| loud（喊得最响的）| calm（音量最平常的）。
/// 打分：声纹相似度（和 --ref 那几天本人说话比）；口音由能听音频的 qwen3.5-omni-plus 打 1–10 分（10 = 像美国本地人），
/// 用系统音色校准过才可信。另记响度、语速、基频，看“激动”的样本有没有带来激动的声音。
/// </summary>
static class CloneTune
{
    private static readonly string[] Short =
    {
        "Hey bro.", "You got a mic?", "Watch out, behind you!", "I'm down.", "Two on the left.", "Pick me up.",
        "Nice one!", "Let's get out of here.", "Where are you going?", "Cover me.",
    };

    private static readonly string[] Long =
    {
        "Bro, what do you think about the new update? I switched to a bigger model and added voice cloning, so what you're hearing right now is my own voice.",
        "Alright, here's the plan. We check the warehouse up north first because there's way more loot over there, then we all head to the exfil together.",
        "I think there's a whole squad camping inside the hospital, so let's not rush in. Throw a smoke, wait a few seconds, and push from the back door.",
        "My bad, I totally didn't see that guy on the second floor. If you can pick me up real quick, I've still got plenty of ammo and a couple of grenades.",
    };

    private sealed record Synth(string Name, double Rate = 1.22, bool Hint = false, string? Instruction = null, string Prefix = "", bool Split = false);

    private static readonly Synth[] Synths =
    {
        new("plain"),                                   // 1.0.8 的做法
        new("plain-r1", Rate: 1.0),
        new("hint", Hint: true),
        new("accent", Instruction: "Speak English with a natural native American accent, keeping your own voice."),
        new("accent-hint", Hint: true, Instruction: "Speak English with a natural native American accent, keeping your own voice."),
        new("accent-zh", Instruction: "用地道的美式英语口音说，保持原本的音色。"),
        new("native", Instruction: "Pronounce like a native English speaker."),
        new("split", Split: true),
        new("fluent", Instruction: "Speak fluent, natural English. Keep the voice and timbre unchanged."),
        new("linking", Instruction: "Use natural English stress, rhythm and linking between words."),
        new("keep-zh", Instruction: "保持本人的嗓音和音色不变，英语说得流利自然、连读。"),
        new("casual-en", Instruction: "Talk casually in English."),
        new("tag-fluent", Prefix: "[fluent] "),
        new("tag-casual", Prefix: "[casual] "),
        new("split-hint", Hint: true, Split: true),
        new("excited-ins", Instruction: "Sound excited and urgent, keeping your own voice."),
        new("excited-tag", Prefix: "[excited] "),
    };

    private sealed record Voice(string Name, string Id, string Model);

    public static async Task<int> RunAsync(AppConfig cfg, string key, string uttDir, string[] refDays, string voicesSpec, string samplesSpec,
        string[] synthNames, string[] sets, bool judge, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var model = Path.Combine(FindRoot(), "models", "speaker_campplus_zh_en.onnx");
        using var emb = new SpeakerEmbedder(model);
        var refs = Clips(uttDir, refDays).Where(c => c.Length >= 24000).Select(c => emb.Embed(c)).Where(e => e != null).Select(e => e!).ToList();
        var me = Normalize(Mean(refs));
        Console.WriteLine($"本人声纹：{string.Join(",", refDays)} 共 {refs.Count} 句");

        var voices = new List<Voice>();
        foreach (var v in voicesSpec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, rest) = Cut(v, '=');
            var (id, m) = Cut(rest, '@');
            voices.Add(new Voice(name, id, m == "" ? VoiceCatalog.QwenAudio : m));
        }

        var custom = new VoiceCustomization(cfg.DashScope, key);
        var created = new List<string>();
        foreach (var s in samplesSpec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, rest) = Cut(s, '=');
            var (spec, m) = Cut(rest, '@');
            var p = spec.Split(':');
            var (wav, seconds, note) = BuildSample(uttDir, p[0].Split('+'), p[1], double.Parse(p[2]));
            File.WriteAllBytes(Path.Combine(outDir, $"sample-{name}.wav"), wav);
            var r = await custom.CloneAsync(wav, "gvttune", m, CancellationToken.None, "zh", preprocess: false, maxPromptSeconds: (int)Math.Ceiling(seconds));
            created.Add(r.VoiceId);
            if (!await custom.WaitReadyAsync(r.VoiceId, TimeSpan.FromMinutes(3), CancellationToken.None)) { Console.WriteLine($"{name}：审核没通过"); continue; }
            Console.WriteLine($"{name}：{note} → {r.VoiceId}");
            voices.Add(new Voice(name, r.VoiceId, m));
        }

        var svc = new DashScopeServices(cfg.DashScope, key, new Glossary());
        var synths = synthNames.Select(n => Synths.First(x => x.Name == n)).ToArray();
        var rows = new List<object>();
        Console.WriteLine();
        Console.WriteLine("| 音色 | 合成方式 | 句子 | 声纹相似度 | 口音分 | 响度 dB | 秒/句 | 基频 Hz | 首包 ms |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
        try
        {
            foreach (var v in voices)
                foreach (var s in synths)
                    foreach (var set in sets)
                    {
                        var lines = set == "short" ? Short : Long;
                        var dir = Path.Combine(outDir, $"{v.Name}_{s.Name}_{set}");
                        Directory.CreateDirectory(dir);
                        var all = new List<float[]>();
                        var firsts = new List<double>();
                        var seconds = new List<double>();
                        for (int i = 0; i < lines.Length; i++)
                        {
                            var pcm = new List<float>();
                            var parts = s.Split ? System.Text.RegularExpressions.Regex.Split(lines[i], @"(?<=[.!?])\s+|(?<=,)\s+(?=so |and |then |but )") : [lines[i]];
                            var tts = new TtsVoice(v.Model, v.Id, s.Rate, s.Hint ? "en" : null, s.Instruction);
                            try
                            {
                                foreach (var part in parts)
                                {
                                    await using var session = svc.PrepareTts(tts);
                                    var sw = System.Diagnostics.Stopwatch.StartNew();
                                    double? first = null;
                                    await session.SpeakAsync(s.Prefix + part, a => { first ??= sw.Elapsed.TotalMilliseconds; pcm.AddRange(a); }, CancellationToken.None);
                                    if (first is { } f) firsts.Add(f);
                                }
                            }
                            catch (Exception ex) { Console.WriteLine($"  {v.Name} {s.Name} #{i + 1} 合成失败：{ex.Message.Split('\n')[0]}"); continue; }
                            var full = pcm.ToArray();
                            using (var w = new WaveFileWriter(Path.Combine(dir, $"{i + 1:D2}.wav"), new WaveFormat(svc.TtsSampleRate, 16, 1))) w.Write(PcmConvert.FloatToPcm16(full));
                            seconds.Add(full.Length / (double)svc.TtsSampleRate);
                            all.Add(new LinearResampler(svc.TtsSampleRate, 16000, 1).Process(full));
                        }
                        if (all.Count == 0) continue;
                        var sim = emb.Embed(Concat(all, 0.3)) is { } e ? Dot(e, me) : double.NaN;
                        double accent = double.NaN;
                        Notes.Clear();
                        if (judge)
                        {
                            // 短句拼成几组再听（一两个词听不出口音），每组听两遍取平均
                            var groups = set == "short" ? all.Chunk(3).Select(g => Concat(g, 0.4)).ToList() : all;
                            var scores = (await Task.WhenAll(groups.Concat(groups).Select(g => JudgeAsync(cfg, key, g)))).Where(x => x > 0).ToList();
                            if (scores.Count > 0) accent = scores.Average();
                            File.WriteAllLines(Path.Combine(dir, "judge.txt"), Notes);
                        }
                        var whole = Concat(all, 0);
                        var level = UrgencyMeter.Measure(whole, "").LevelDb;
                        var f0 = MedianF0(whole);
                        var ms = firsts.Count == 0 ? double.NaN : firsts.OrderBy(x => x).ElementAt(firsts.Count / 2);
                        Console.WriteLine($"| {v.Name} | {s.Name} | {set} | {sim:F3} | {accent:F1} | {level:F1} | {seconds.Average():F2} | {f0:F0} | {ms:F0} |");
                        rows.Add(new { voice = v.Name, synth = s.Name, set, sim, accent, level, seconds = seconds.Average(), f0, firstMs = ms });
                    }
        }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, "results.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
            foreach (var id in created)
                try { await custom.DeleteAsync(id, CancellationToken.None); } catch (Exception ex) { Console.WriteLine($"删除 {id} 失败：{ex.Message}"); }
            Console.WriteLine($"已删除 {created.Count} 个测试音色；WAV 和结果：{outDir}");
        }
        return 0;
    }

    private static (byte[] Wav, double Seconds, string Note) BuildSample(string uttDir, string[] days, string pick, double targetSeconds)
    {
        var clips = Clips(uttDir, days)
            .Select(c => (Pcm: c, Report: VoiceSample.Analyze(c, 16000), Energy: UrgencyMeter.Measure(c, "")))
            .Where(x => x.Report.SpeechSeconds >= 1.2 && x.Report.SnrDb >= 20 && x.Report.ClippedRatio < 0.0005)
            .ToList();
        var median = clips.Select(x => x.Energy.LevelDb).OrderBy(x => x).ElementAt(clips.Count / 2);
        var ordered = pick switch
        {
            "loud" => clips.OrderByDescending(x => x.Energy.LevelDb),
            "calm" => clips.OrderBy(x => Math.Abs(x.Energy.LevelDb - median)).ThenByDescending(x => x.Report.SpeechSeconds),
            _ => clips.OrderByDescending(x => x.Report.SpeechSeconds),
        };
        var picked = new List<float[]>();
        double total = 0, level = 0;
        foreach (var x in ordered)
        {
            double len = x.Pcm.Length / 16000.0;
            if (picked.Count > 0 && total + len + 0.35 > targetSeconds) continue;
            picked.Add(x.Pcm);
            total += len + 0.35;
            level += x.Energy.LevelDb;
            if (total >= targetSeconds - 1) break;
        }
        var sample = Concat(picked, 0.35);
        return (VoiceSample.ToUploadWav(sample, 16000), Math.Min(30, sample.Length / 16000.0),
            $"{pick} {picked.Count} 句 {sample.Length / 16000.0:F1} 秒，平均响度 {level / picked.Count:F1} dB（全部中位数 {median:F1}）");
    }

    /// <summary>让能听音频的模型给口音打分；失败返回 0。</summary>
    private static async Task<double> JudgeAsync(AppConfig cfg, string key, float[] mono16)
    {
        using var ms = new MemoryStream();
        using (var w = new WaveFileWriter(ms, new WaveFormat(16000, 16, 1))) w.Write(PcmConvert.FloatToPcm16(mono16));
        var body = new
        {
            model = "qwen3.5-omni-plus",
            stream = true,
            modalities = new[] { "text" },
            temperature = 0.0,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "input_audio", input_audio = new { data = "data:audio/wav;base64," + Convert.ToBase64String(ms.ToArray()), format = "wav" } },
                        new { type = "text", text = "You are a strict phonetics examiner. This English speech may come from a voice clone of a Mandarin speaker. Listen closely for Mandarin-accent features: syllable-timed rhythm instead of stress-timed, full vowels where natives reduce them, Chinese-style intonation or tone on single words, dropped or added final consonants, th/v/r/l substitutions, missing linking. List what you actually hear in one or two short sentences. Then give a final line exactly like SCORE: n, where 1 = very heavy Mandarin accent, 5 = clearly accented, 8 = slight trace, 10 = indistinguishable from a native American." },
                    },
                },
            },
        };
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, cfg.DashScope.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req);
                var text = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) { if (attempt == 2) Console.WriteLine("  评分失败：" + text[..Math.Min(200, text.Length)]); await Task.Delay(1500); continue; }
                var answer = new StringBuilder();
                foreach (var line in text.Split('\n').Where(l => l.StartsWith("data: ") && !l.Contains("[DONE]")))
                {
                    using var doc = JsonDocument.Parse(line[6..]);
                    if (doc.RootElement.TryGetProperty("choices", out var c) && c.GetArrayLength() > 0
                        && c[0].TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var t) && t.ValueKind == JsonValueKind.String)
                        answer.Append(t.GetString());
                }
                Notes.Enqueue(answer.ToString().ReplaceLineEndings(" "));
                var m = System.Text.RegularExpressions.Regex.Match(answer.ToString(), @"SCORE:\W*(\d+(\.\d+)?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            }
            catch (Exception ex) when (attempt < 2) { _ = ex; await Task.Delay(1500); }
            catch (Exception ex) { Console.WriteLine("  评分失败：" + ex.Message); }
        }
        return 0;
    }

    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> Notes = new();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>有声帧基频的中位数（自相关，70–350 Hz）。</summary>
    private static double MedianF0(float[] x)
    {
        var f0 = new List<double>();
        const int frame = 640;
        for (int s = 0; s + frame + 230 < x.Length; s += 320)
        {
            double e0 = 0;
            for (int i = 0; i < frame; i++) e0 += x[s + i] * x[s + i];
            if (e0 / frame < 1e-4) continue;
            double best = 0;
            int lag = 0;
            for (int l = 45; l <= 228; l++)
            {
                double r = 0, e = 0;
                for (int i = 0; i < frame; i++) { r += x[s + i] * x[s + i + l]; e += x[s + i + l] * x[s + i + l]; }
                double n = r / Math.Sqrt(e0 * e + 1e-12);
                if (n > best) { best = n; lag = l; }
            }
            if (best > 0.6) f0.Add(16000.0 / lag);
        }
        return f0.Count == 0 ? 0 : f0.OrderBy(v => v).ElementAt(f0.Count / 2);
    }

    private static (string, string) Cut(string s, char c)
    {
        var i = s.IndexOf(c);
        return i < 0 ? (s, "") : (s[..i], s[(i + 1)..]);
    }

    private static IEnumerable<float[]> Clips(string dir, string[] days)
        => Directory.GetFiles(dir, "*-send-*.wav").Where(f => days.Any(d => Path.GetFileName(f).StartsWith(d))).OrderBy(f => f).Select(Load16k);

    private static float[] Load16k(string path)
    {
        using var r = new WaveFileReader(path);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var s = new float[n / 2];
        for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return r.WaveFormat.SampleRate == 16000 ? s : new LinearResampler(r.WaveFormat.SampleRate, 16000, 1).Process(s);
    }

    private static float[] Concat(IEnumerable<float[]> parts, double gapSeconds)
    {
        var gap = new float[(int)(16000 * gapSeconds)];
        var list = new List<float>();
        foreach (var p in parts) { if (list.Count > 0) list.AddRange(gap); list.AddRange(p); }
        return list.ToArray();
    }

    private static double Dot(float[] a, float[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }
    private static float[] Mean(List<float[]> xs) { var m = new float[xs[0].Length]; foreach (var x in xs) for (int i = 0; i < m.Length; i++) m[i] += x[i] / xs.Count; return m; }
    private static float[] Normalize(float[] v) { var n = (float)Math.Sqrt(v.Sum(x => x * x)); return v.Select(x => x / n).ToArray(); }

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "models"))) return d.FullName;
        return AppContext.BaseDirectory;
    }
}
