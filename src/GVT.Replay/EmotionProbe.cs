using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Speakers;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

/// <summary>
/// 复刻音色的情绪实测：用现在发给队友的声音，把几句话按“不带 / 行内情绪标签 / 情绪指令”各合成一遍，
/// 回识别（标签有没有被念出来）、量音量和音高（声音有没有变）、和本人按键说话的录音比声纹（像不像）。
///   GVT.Replay emotion [--out 目录]
/// </summary>
internal static class EmotionProbe
{
    private static readonly (string Tag, string Adjective, string Line)[] Cases =
    {
        ("angry", "angry", "Why would you do that? You just got us both killed!"),
        ("excited", "excited", "No way, we actually got the loot! Let's go!"),
        ("panicked", "panicked", "He's right behind me, get over here, quick!"),
        ("shouting", "like you are shouting", "Push now, push now, he's one shot!"),
        ("sad", "sad", "Man, I lost all of my gear again."),
        ("amazed", "amazed", "Did you see that shot? That was unbelievable."),
        ("sarcastic", "sarcastic", "Oh great, nice job, you really helped a lot there."),
    };

    public static async Task<int> RunAsync(AppConfig cfg, string outDir)
    {
        var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key");
        var dc = cfg.DashScope;
        var current = cfg.Send.ToTts(dc.TtsModel);
        var plain = current with { Instruction = null };
        Directory.CreateDirectory(outDir);
        using var embedder = new SpeakerEmbedder(FindModel(cfg));
        var me = OwnVoice(embedder);

        var variants = new List<(string Name, Func<(string Tag, string Adjective, string Line), (TtsVoice Voice, string Text)> Make)>
        {
            ("A 现在的声音", c => (current, c.Line)),
            ("B 现在的声音+标签", c => (current, $"[{c.Tag}]{c.Line}")),
            ("C 现在的声音+指令", c => (current with { Instruction = Join(current.Instruction, $"Sound {c.Adjective}.") }, c.Line)),
        };
        if (current.Instruction != null)
        {
            variants.Add(("D 不带发音指令", c => (plain, c.Line)));
            variants.Add(("E 不带发音指令+标签", c => (plain, $"[{c.Tag}]{c.Line}")));
            variants.Add(("F 不带发音指令+情绪指令", c => (plain with { Instruction = $"Sound {c.Adjective}." }, c.Line)));
        }

        var report = new StringBuilder("变体\t情绪\t时长s\t音量dB\t音高Hz\t像本人\t回识别\n");
        Console.WriteLine($"声音 {current.Model}，现在的指令：{current.Instruction ?? "（无）"}，本人基准 {(me == null ? "没有录音" : "来自按键说话录音")}");
        foreach (var (name, make) in variants)
        {
            var all = new List<float>();
            var rows = new List<(double Seconds, double Db, double Pitch, double Sim, bool Leaked)>();
            foreach (var c in Cases)
            {
                var (voice, text) = make(c);
                var pcm = await Retry(async () =>
                {
                    var audio = new List<float>();
                    await using var tts = CosyVoiceSession.Prepare(dc, key, voice);
                    await tts.SpeakAsync(text, s => audio.AddRange(s), CancellationToken.None);
                    return audio;
                });
                all.AddRange(pcm);
                all.AddRange(new float[dc.TtsSampleRate * 3 / 5]);

                var low = To16k(pcm.ToArray(), dc.TtsSampleRate);
                var heard = await Retry(async () =>
                {
                    await using var asr = DashScopeServices.StartAsr(dc, key, new AsrRequest("en") { Model = Qwen3AsrRealtimeSession.ModelPrefix });
                    asr.Push(low);
                    return await asr.FinishAsync(CancellationToken.None);
                });
                var level = UrgencyMeter.Measure(low, c.Line);
                var e = embedder.Embed(low);
                var sim = me != null && e != null ? SpeakerEmbedder.Cosine(me, e) : double.NaN;
                var pitch = Pitch(low);
                // 回识别比原句多出了标签里的词：标签被念出来了
                bool leaked = heard.Contains(c.Tag, StringComparison.OrdinalIgnoreCase) && !c.Line.Contains(c.Tag, StringComparison.OrdinalIgnoreCase);
                rows.Add((pcm.Count / (double)dc.TtsSampleRate, level.LevelDb, pitch, sim, leaked));
                report.AppendLine($"{name}\t{c.Tag}\t{rows[^1].Seconds:F2}\t{level.LevelDb:F1}\t{pitch:F0}\t{sim:F3}\t{heard}");
                if (leaked) Console.WriteLine($"  {name} [{c.Tag}] 标签被念出来了：{heard}");
            }
            using (var w = new WaveFileWriter(Path.Combine(outDir, name + ".wav"), new WaveFormat(dc.TtsSampleRate, 16, 1)))
                w.Write(PcmConvert.FloatToPcm16(all.ToArray()));
            Console.WriteLine($"{name}：时长 {rows.Average(r => r.Seconds):F2}s 音量 {rows.Average(r => r.Db):F1}dB 音高 {rows.Average(r => r.Pitch):F0}Hz 像本人 {rows.Average(r => r.Sim):F3} 念出标签 {rows.Count(r => r.Leaked)}/{rows.Count}");
        }
        // 日语、韩语：只看标签会不会被念出来（不带和带标签的回识别对照着看）
        foreach (var (language, line) in new[] { ("ja", "後ろにいるぞ、早く来てくれ！"), ("ko", "뒤에 있어, 빨리 와 줘!") })
        {
            var voice = cfg.Send.ToTts(dc.TtsModel, language);
            foreach (var tag in new[] { "", "panicked", "shouting" })
            {
                var pcm = await Retry(async () =>
                {
                    var audio = new List<float>();
                    await using var tts = CosyVoiceSession.Prepare(dc, key, voice);
                    await tts.SpeakAsync(tag == "" ? line : $"[{tag}]{line}", s => audio.AddRange(s), CancellationToken.None);
                    return audio;
                });
                var low = To16k(pcm.ToArray(), dc.TtsSampleRate);
                var heard = await Retry(async () =>
                {
                    await using var asr = DashScopeServices.StartAsr(dc, key, new AsrRequest(language) { Model = Qwen3AsrRealtimeSession.ModelPrefix });
                    asr.Push(low);
                    return await asr.FinishAsync(CancellationToken.None);
                });
                Console.WriteLine($"{language} [{tag}] {pcm.Count / (double)dc.TtsSampleRate:F2}s 回识别：{heard}");
                report.AppendLine($"{language}\t{tag}\t{pcm.Count / (double)dc.TtsSampleRate:F2}\t\t\t\t{heard}");
            }
        }
        File.WriteAllText(Path.Combine(outDir, "report.tsv"), report.ToString(), new UTF8Encoding(true));
        Console.WriteLine($"样品和明细写到 {Path.GetFullPath(outDir)}（每个 wav 里按 {string.Join("、", Cases.Select(c => c.Tag))} 的顺序念）");
        return 0;
    }

    /// <summary>服务偶尔断连接：最多试三次。</summary>
    private static async Task<T> Retry<T>(Func<Task<T>> run)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return await run(); }
            catch (Exception ex) when (attempt < 3)
            {
                Console.WriteLine($"  失败重试：{ex.Message}");
                await Task.Delay(1000 * attempt);
            }
        }
    }

    private static string Join(string? first, string second) => first == null ? second : first + " " + second;

    private static string FindModel(AppConfig cfg)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "GameVoiceTranslator.sln"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? AppContext.BaseDirectory, cfg.Receive.SpeakerModelPath);
    }

    /// <summary>本人的声纹基准：最近几段较长的按键说话录音（开了“保存识别音频”才有）的平均。</summary>
    private static float[]? OwnVoice(SpeakerEmbedder embedder)
    {
        var dir = Path.Combine(Log.LogDirectory, "utterances");
        if (!Directory.Exists(dir)) return null;
        var vectors = new List<float[]>();
        foreach (var f in new DirectoryInfo(dir).GetFiles("*-send-*.wav").Where(f => f.Length > 16000 * 2 * 3).OrderByDescending(f => f.Name).Take(40))
        {
            using var r = new WaveFileReader(f.FullName);
            var bytes = new byte[r.Length];
            int n = r.Read(bytes, 0, bytes.Length);
            if (embedder.Embed(PcmConvert.Pcm16ToFloat(bytes.AsSpan(0, n))) is { } v) vectors.Add(v);
        }
        if (vectors.Count == 0) return null;
        var sum = new float[vectors[0].Length];
        foreach (var v in vectors) for (int i = 0; i < sum.Length; i++) sum[i] += v[i];
        var norm = Math.Sqrt(sum.Sum(x => (double)x * x));
        for (int i = 0; i < sum.Length; i++) sum[i] = (float)(sum[i] / norm);
        return sum;
    }

    private static float[] To16k(float[] pcm, int rate)
    {
        var bytes = PcmConvert.FloatToPcm16(pcm);
        using var reader = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(rate, 16, 1));
        var resampled = new WdlResamplingSampleProvider(reader.ToSampleProvider(), 16000);
        var result = new List<float>((int)((long)pcm.Length * 16000 / rate) + 1600);
        var buffer = new float[1600];
        int got;
        while ((got = resampled.Read(buffer, 0, buffer.Length)) > 0) result.AddRange(buffer.AsSpan(0, got));
        return result.ToArray();
    }

    /// <summary>有声帧基频的中位数（自相关法，60–400 Hz）。</summary>
    private static double Pitch(float[] pcm16k)
    {
        const int frame = 640, hop = 320;
        var values = new List<double>();
        for (int start = 0; start + frame + 267 <= pcm16k.Length; start += hop)
        {
            double energy = 0;
            for (int i = 0; i < frame; i++) energy += pcm16k[start + i] * pcm16k[start + i];
            if (energy / frame < 1e-4) continue;
            double best = 0;
            int lag = 0;
            for (int l = 40; l <= 266; l++)
            {
                double xy = 0, yy = 0;
                for (int i = 0; i < frame; i++) { xy += pcm16k[start + i] * pcm16k[start + i + l]; yy += pcm16k[start + i + l] * pcm16k[start + i + l]; }
                var score = xy / Math.Sqrt(energy * yy + 1e-12);
                if (score > best) { best = score; lag = l; }
            }
            if (best > 0.5) values.Add(16000.0 / lag);
        }
        if (values.Count == 0) return 0;
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>
    /// emotion-labels：看翻译顺带给的情绪标签准不准。几句情绪明显的话 + 最近发给队友的录音原话，
    /// 各打印标签和译文（同一句不带情绪判断时的译文不一样时也打出来）。
    /// </summary>
    public static async Task<int> LabelsAsync(ITranslator translator, string utteranceDir, int recent = 40)
    {
        string[] obvious =
        [
            "你他妈到底在干什么啊！", "卧槽牛逼！我们拿到大金了！", "他在我后面！快来快来快来！", "冲冲冲冲冲！打死他！",
            "唉，我装备又全没了。", "我靠，刚才那一枪你看到没有？", "哟，你可真是帮了大忙啊。",
        ];
        var sent = Directory.Exists(utteranceDir)
            ? Directory.GetFiles(utteranceDir, "*-send-*.txt").OrderByDescending(f => f, StringComparer.Ordinal)
                .Select(f => File.ReadAllText(f).Trim()).Where(t => t.Length > 1).Distinct().Take(recent).ToList()
            : [];
        foreach (var (title, lines) in new[] { ("情绪明显的句子", obvious.ToList()), ("最近发给队友的原话", sent) })
        {
            Console.WriteLine($"== {title}（{lines.Count} 句）==");
            int tagged = 0;
            foreach (var line in lines)
            {
                var toned = await translator.TranslateWithToneAsync(line, Direction.ZhToEn, [], CancellationToken.None);
                var plain = await translator.TranslateAsync(line, Direction.ZhToEn, [], CancellationToken.None);
                if (toned.Emotion.Length > 0) tagged++;
                Console.WriteLine($"[{(toned.Emotion.Length > 0 ? toned.Emotion : "平静")}] {line} → {toned.Text}" + (toned.Text == plain.Text ? "" : $"  ‖ 不判断情绪时：{plain.Text}"));
            }
            Console.WriteLine($"带标签 {tagged}/{lines.Count}");
        }
        return 0;
    }
}
