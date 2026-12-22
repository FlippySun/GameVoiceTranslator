using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Speakers;
using NAudio.Wave;

/// <summary>
/// clone-sim：声音复刻“像不像本人”的客观对比。clone 子命令只测了听不听得懂和延迟，没测像不像。
///
///   clone-sim &lt;utterances 目录&gt; --ref 20261128,20261206 --sample 20261219 --holdout 20261221
///             [--variants qa-pre,qa-raw,cv-raw] [--sample-seconds 20] [--out 目录] [--keep]
///
/// 1. 本人声纹：--ref 那几天我自己说的话（send）每句的声纹取平均。
/// 2. 上限：--holdout 那天我自己说的话，每 6 句拼一组，和本人声纹比（“真的是我”能拿多少分）。
/// 3. 复刻样本：--sample 那天最长、最干净的几句拼成约 20 秒，按真实产品流程（VoiceSample.ToUploadWav）上传。
/// 4. 每种复刻做法建一个音色，用几种合成方式各说一组英文 / 中文，拼起来和本人声纹比。
///    下限：系统音色（Andy、Kai、龙寒…）——完全不是我。
/// 声纹模型：models/speaker_campplus_zh_en.onnx（中英双语，区分队友用的同一个）。所有 WAV 导出供人耳盲听。
/// </summary>
static class CloneSim
{
    private static readonly string[] En =
    {
        "Two on the left, second floor.", "I'm down, can you pick me up?", "Wait for the chopper, then we exfil together.",
        "I've got the key, cover me while I open the door.", "We already looted that building, let's move.",
        "Hold this corner, I'll flank from the right.", "My bad, I didn't see him there.", "Good game, guys. Same squad next round?",
        "Throw a smoke before we cross the road.", "Can you drop me some ammo?", "There's a Colossus over there, I can't handle it.",
        "Bro, these guns are fully kitted, don't take them to PvP.",
    };
    private static readonly string[] Zh =
    {
        "左边两个，在二楼。", "我倒了，能不能来扶我一下？", "等直升机来了我们一起撤。", "钥匙在我这儿，你掩护我开门。",
        "这栋楼我们已经搜过了，走吧。", "你守住这个角，我从右边绕过去。", "我的锅，刚才没看到他。", "打得好兄弟，下一把还一起吗？",
    };

    private sealed record Clone(string Name, string Model, bool Preprocess);
    private static readonly Clone[] Clones =
    {
        new("qa-pre", VoiceCatalog.QwenAudio, true),     // 1.0.6 的做法：上传时降噪
        new("qa-raw", VoiceCatalog.QwenAudio, false),    // 不降噪（官方：安静环境关掉最能还原音色）
        new("cv-raw", "cosyvoice-v3.5-flash", false),
        new("qap-raw", "qwen-audio-3.1-tts-plus", false), // 主打音质（配音、有声书）
        new("cvp-raw", "cosyvoice-v3.5-plus", false),
    };

    /// <summary>合成方式：语言、是否带风格指令、语速、是否传 language_hints。</summary>
    private sealed record Synth(string Name, string Lang, VoiceStyle Style, double Rate, bool Hint);
    private static readonly Synth[] Synths =
    {
        new("en-casual", "en", VoiceStyle.Casual, 1.22, true),   // 1.0.6 实际用法：开黑口语 + 1.22 倍速
        new("en-plain", "en", VoiceStyle.Standard, 1.0, true),   // 不带风格指令
        new("en-nohint", "en", VoiceStyle.Standard, 1.0, false), // 也不传 language_hints
        new("en-instr-nohint", "en", VoiceStyle.Casual, 1.0, false), // 带开黑口语指令、不传 language_hints
        new("en-casual-nohint", "en", VoiceStyle.Casual, 1.22, false), // 开黑口语 + 1.22 倍速、不传 language_hints
        new("en-new", "en", VoiceStyle.Standard, 1.22, false), // 1.0.7 的做法：不带指令、不传语种提示、1.22 倍速
        new("zh-plain", "zh", VoiceStyle.Standard, 1.0, true),   // 说中文：和样本同一种语言
    };

    public static async Task<int> RunAsync(AppConfig cfg, string key, string uttDir, string[] refDays, string sampleDay, string holdoutDay,
        string[] variantNames, double sampleSeconds, string outDir, bool keep, string[] synthNames, string[] baselineEn, string[] baselineZh, string[]? existing = null)
    {
        Directory.CreateDirectory(outDir);
        var model = Path.Combine(AppContext.BaseDirectory, "models", "speaker_campplus_zh_en.onnx");
        if (!File.Exists(model)) model = Path.Combine(FindRoot(), "models", "speaker_campplus_zh_en.onnx");
        using var emb = new SpeakerEmbedder(model);

        // 1. 本人声纹
        var refClips = Clips(uttDir, refDays).Where(c => c.Pcm.Length >= 16000 * 1.5).ToList();
        var refEmbs = refClips.Select(c => emb.Embed(c.Pcm)).Where(e => e != null).Select(e => e!).ToList();
        var me = Normalize(Mean(refEmbs));
        Console.WriteLine($"本人声纹：{string.Join(",", refDays)} 共 {refEmbs.Count} 句");

        // 2. 上限：另一天的我自己，每 6 句一组
        var hold = Clips(uttDir, new[] { holdoutDay }).Where(c => c.Pcm.Length >= 16000).ToList();
        var selfScores = hold.Chunk(6).Where(g => g.Length == 6).Select(g => Score(emb, me, Concat(g.Select(c => c.Pcm), 16000))).Where(s => !double.IsNaN(s)).ToList();
        Console.WriteLine($"上限（{holdoutDay} 我自己说的话，每 6 句一组，{selfScores.Count} 组）：中位数 {Median(selfScores):F3}，最低 {selfScores.DefaultIfEmpty(double.NaN).Min():F3}");

        // 3. 复刻样本
        var sampleClips = Clips(uttDir, new[] { sampleDay })
            .Select(c => (c, r: VoiceSample.Analyze(c.Pcm, 16000)))
            .Where(x => x.r.SpeechSeconds >= 1.5 && x.r.SnrDb >= 20 && x.r.ClippedRatio < 0.0005)
            .OrderByDescending(x => x.r.SpeechSeconds).ToList();
        var picked = new List<float[]>();
        double secs = 0;
        foreach (var (c, r) in sampleClips)
        {
            if (secs >= sampleSeconds) break;
            picked.Add(c.Pcm);
            secs += r.SpeechSeconds;
        }
        var sample = Concat(picked, 16000, gapSeconds: 0.35);
        var rep = VoiceSample.Analyze(sample, 16000);
        Console.WriteLine($"复刻样本：{sampleDay} 的 {picked.Count} 句，{rep.TotalSeconds:F1} 秒（有效 {rep.SpeechSeconds:F1} 秒，最长停顿 {rep.LongestPauseSeconds:F1} 秒，信噪比 {rep.SnrDb:F0} dB）");
        Console.WriteLine($"  样本本身和本人声纹：{Score(emb, me, sample):F3}");
        var wav = VoiceSample.ToUploadWav(sample, 16000);
        File.WriteAllBytes(Path.Combine(outDir, "sample-upload.wav"), wav);

        var custom = new VoiceCustomization(cfg.DashScope, key);
        var svc = new DashScopeServices(cfg.DashScope, key, new Glossary());
        var results = new List<(string Voice, string Synth, double Score, int Lines)>();
        var synths = Synths.Where(s => synthNames.Length == 0 || synthNames.Contains(s.Name)).ToArray();

        // 4. 下限：系统音色
        // 系统音色中英文各说一遍：同一个音色换语言后相似度掉多少，就是声纹模型本身对换语言的扣分
        foreach (var v in baselineEn.Concat(baselineZh).Distinct())
            foreach (var lang in new[] { "en", "zh" })
                results.Add(await RunVoice(svc, emb, me, outDir, "系统 " + v, VoiceCatalog.Resolve(v, 1.0, VoiceStyle.Standard, "", cfg.DashScope.TtsModel, lang) with { LanguageHint = lang }, lang, lang + "-plain"));

        // 4b. 账号里已有的复刻音色（例如用户在软件里实际录的“我的声音”），格式 voiceId 或 voiceId@model
        foreach (var ex in existing ?? Array.Empty<string>())
        {
            var parts = ex.Split('@');
            var exModel = parts.Length > 1 ? parts[1] : VoiceCatalog.QwenAudio;
            foreach (var s in synths)
            {
                var instr = exModel.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase) ? VoiceCatalog.InstructionFor(s.Style, s.Lang) : null;
                results.Add(await RunVoice(svc, emb, me, outDir, "已有 " + parts[0][^8..], new TtsVoice(exModel, parts[0], s.Rate, s.Hint ? s.Lang : null, instr), s.Lang, s.Name));
            }
        }

        // 5. 复刻
        var created = new List<string>();
        foreach (var cl in Clones.Where(c => variantNames.Length == 0 || variantNames.Contains(c.Name)))
        {
            string id;
            try
            {
                var r = await custom.CloneAsync(wav, "gvtsim", cl.Model, CancellationToken.None, "zh", cl.Preprocess);
                id = r.VoiceId;
                created.Add(id);
                if (!await custom.WaitReadyAsync(id, TimeSpan.FromMinutes(3), CancellationToken.None)) { Console.WriteLine($"{cl.Name}：审核没通过"); continue; }
            }
            catch (Exception ex) { Console.WriteLine($"{cl.Name}：复刻失败 {ex.Message.Split('\n')[0]}"); continue; }
            Console.WriteLine($"{cl.Name}：音色就绪 {id}");
            foreach (var s in synths)
            {
                var instr = VoiceCatalog.InstructionFor(s.Style, s.Lang);
                if (!cl.Model.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase)) instr = null;
                var tts = new TtsVoice(cl.Model, id, s.Rate, s.Hint ? s.Lang : null, instr);
                results.Add(await RunVoice(svc, emb, me, outDir, "复刻 " + cl.Name, tts, s.Lang, s.Name));
            }
        }

        Console.WriteLine();
        Console.WriteLine($"| 音色 | 合成方式 | 和本人声纹的相似度 |（上限：我自己 {Median(selfScores):F2}）");
        Console.WriteLine("|---|---|---|");
        foreach (var r in results) Console.WriteLine($"| {r.Voice} | {r.Synth} | {r.Score:F3} |");
        File.WriteAllText(Path.Combine(outDir, "results.json"), JsonSerializer.Serialize(new { self = selfScores, results = results.Select(r => new { r.Voice, r.Synth, r.Score, r.Lines }) }, AppConfig.JsonOptions));
        Console.WriteLine("WAV 和结果：" + outDir);

        foreach (var id in created)
        {
            if (keep) { Console.WriteLine("保留测试音色 " + id); continue; }
            try { await custom.DeleteAsync(id, CancellationToken.None); } catch (Exception ex) { Console.WriteLine($"删除 {id} 失败：{ex.Message}"); }
        }
        return 0;
    }

    /// <summary>
    /// clone-score：不调接口，只给 clone-sim 导出的 WAV 重新打分。
    /// 每个目录：拼起来的相似度 + 按句子重抽 100 次的 90% 区间；再给出同一音色“说中文 vs 说英文”之间的相似度（看声纹模型本身对换语言扣多少分）。
    /// </summary>
    public static int Score(string uttDir, string[] refDays, string simDir)
    {
        var model = Path.Combine(FindRoot(), "models", "speaker_campplus_zh_en.onnx");
        using var emb = new SpeakerEmbedder(model);
        var me = Normalize(Mean(Clips(uttDir, refDays).Where(c => c.Pcm.Length >= 24000).Select(c => emb.Embed(c.Pcm)).Where(e => e != null).Select(e => e!).ToList()));
        var rng = new Random(1);
        var voiceEmb = new Dictionary<string, float[]>();
        Console.WriteLine("| 目录 | 相似度 | 90% 区间 |");
        Console.WriteLine("|---|---|---|");
        foreach (var dir in Directory.GetDirectories(simDir).OrderBy(d => d))
        {
            var lines = Directory.GetFiles(dir, "*.wav").OrderBy(f => f).Select(Load16k).ToList();
            if (lines.Count == 0) continue;
            var whole = Concat(lines, 16000, 0.3);
            if (emb.Embed(whole) is { } e) voiceEmb[Path.GetFileName(dir)] = e;
            var boot = new List<double>();
            for (int b = 0; b < 100; b++)
                boot.Add(Score(emb, me, Concat(Enumerable.Range(0, lines.Count).Select(_ => lines[rng.Next(lines.Count)]), 16000, 0.3)));
            boot.Sort();
            Console.WriteLine($"| {Path.GetFileName(dir)} | {Score(emb, me, whole):F3} | {boot[5]:F3}–{boot[94]:F3} |");
        }
        Console.WriteLine();
        Console.WriteLine("同一音色说中文 vs 说英文：");
        foreach (var zh in voiceEmb.Keys.Where(k => k.EndsWith("_zh-plain")))
        {
            var stem = zh[..^"_zh-plain".Length];
            foreach (var en in voiceEmb.Keys.Where(k => k.StartsWith(stem + "_en")))
                Console.WriteLine($"  {stem}: {en[(stem.Length + 1)..]} {Dot(voiceEmb[zh], voiceEmb[en]):F3}");
        }
        return 0;
    }

    private static async Task<(string, string, double, int)> RunVoice(DashScopeServices svc, SpeakerEmbedder emb, float[] me, string outDir,
        string label, TtsVoice tts, string lang, string synthName)
    {
        var lines = lang == "en" ? En : Zh;
        var firsts = new List<double>();
        var wers = new List<double>();
        var all = new List<float[]>();
        var dir = Path.Combine(outDir, Safe(label + "_" + synthName));
        Directory.CreateDirectory(dir);
        for (int i = 0; i < lines.Length; i++)
        {
            var pcm = new List<float>();
            try
            {
                await using var s = svc.PrepareTts(tts);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double? first = null;
                await s.SpeakAsync(lines[i], p => { first ??= sw.Elapsed.TotalMilliseconds; pcm.AddRange(p); }, CancellationToken.None);
                if (first is { } f) firsts.Add(f);
            }
            catch (Exception ex) { Console.WriteLine($"  {label} {synthName} #{i + 1} 合成失败：{ex.Message.Split('\n')[0]}"); continue; }
            var a = pcm.ToArray();
            using (var w = new WaveFileWriter(Path.Combine(dir, $"{i + 1:D2}.wav"), new WaveFormat(svc.TtsSampleRate, 16, 1))) w.Write(PcmConvert.FloatToPcm16(a));
            all.Add(svc.TtsSampleRate == 16000 ? a : new LinearResampler(svc.TtsSampleRate, 16000, 1).Process(a));
            if (lang == "en") wers.Add(GVT.Core.Quality.Regression.WordErrorRate(lines[i], await RecognizeEnAsync(svc, all[^1])));
        }
        var score = Score(emb, me, Concat(all, 16000, 0.3));
        Console.WriteLine($"  {label,-20} {synthName,-10} {score:F3}（{all.Count} 句，首包中位数 {Median(firsts):F0} ms{(wers.Count > 0 ? $"，回识别 WER {wers.Average():P1}" : "")}）");
        return (label, synthName, score, all.Count);
    }

    /// <summary>把合成的英文再识别一遍（16 kHz），看听不听得懂。</summary>
    private static async Task<string> RecognizeEnAsync(DashScopeServices svc, float[] mono16)
    {
        try
        {
            await using var asr = svc.StartAsr(new AsrRequest("en", null));
            for (int i = 0; i < mono16.Length; i += 3200) asr.Push(mono16.AsSpan(i, Math.Min(3200, mono16.Length - i)));
            return (await asr.FinishAsync(CancellationToken.None)).Trim();
        }
        catch (Exception ex) { return "<识别失败> " + ex.Message; }
    }

    private sealed record Utt(string Name, float[] Pcm);

    private static IEnumerable<Utt> Clips(string dir, string[] days)
        => Directory.GetFiles(dir, "*-send-*.wav").Where(f => days.Any(d => Path.GetFileName(f).StartsWith(d))).OrderBy(f => f)
            .Select(f => new Utt(Path.GetFileNameWithoutExtension(f), Load16k(f)));

    private static float[] Load16k(string path)
    {
        using var r = new WaveFileReader(path);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var s = new float[n / 2];
        for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return r.WaveFormat.SampleRate == 16000 ? s : new LinearResampler(r.WaveFormat.SampleRate, 16000, 1).Process(s);
    }

    private static float[] Concat(IEnumerable<float[]> parts, int rate, double gapSeconds = 0.2)
    {
        var gap = new float[(int)(rate * gapSeconds)];
        var list = new List<float>();
        foreach (var p in parts) { if (list.Count > 0) list.AddRange(gap); list.AddRange(p); }
        return list.ToArray();
    }

    private static double Score(SpeakerEmbedder emb, float[] me, float[] pcm16)
        => emb.Embed(pcm16) is { } e ? Dot(e, me) : double.NaN;

    private static double Dot(float[] a, float[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }
    private static float[] Mean(List<float[]> xs) { var m = new float[xs[0].Length]; foreach (var x in xs) for (int i = 0; i < m.Length; i++) m[i] += x[i] / xs.Count; return m; }
    private static float[] Normalize(float[] v) { var n = (float)Math.Sqrt(v.Sum(x => x * x)); return v.Select(x => x / n).ToArray(); }
    private static double Median(List<double> xs) { if (xs.Count == 0) return double.NaN; var s = xs.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "models"))) return d.FullName;
        return AppContext.BaseDirectory;
    }
}
