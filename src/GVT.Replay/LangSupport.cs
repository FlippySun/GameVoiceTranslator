using System.Diagnostics;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using NAudio.Wave;

/// <summary>
/// 新语言上线前的实测：用各种音色合成这种语言，再让两个识别模型听回来，看每一环是否真的可用（要花少量费用）。
/// GVT.Replay lang-support [--out 目录] [--lang ru]
/// </summary>
internal static class LangSupport
{
    private static readonly (string Lang, string Text, string Native)[] Cases =
    {
        ("ja", "敵が二人、左の建物の二階にいる。まだ突っ込まないで、俺を待って。", "qwen-audio-3.1-tts-flash-nagi_ja"),
        ("ko", "적 두 명이 왼쪽 건물 2층에 있어. 아직 들어가지 말고 나 기다려.", "qwen-audio-3.1-tts-flash-haneul_ko"),
        ("ru", "Двое врагов на втором этаже левого здания. Пока не лезьте, подождите меня.", "qwen-audio-3.1-tts-flash-veter_ru"),
    };

    /// <summary>用已经合成好的录音再测另一个识别模型（lang-support --preview：说话过程中显示文字用的那个）。</summary>
    private static async Task<int> PreviewAsync(AppConfig cfg, string key, string dir)
    {
        foreach (var path in Directory.GetFiles(dir, "*.wav").Order().Where(p => Path.GetFileName(p)[..2] is "ja" or "ko" or "ru").Where((_, i) => i % 3 == 0))
        {
            using var reader = new WaveFileReader(path);
            var samples = reader.ToSampleProvider();
            var all = new List<float>();
            var buffer = new float[4800];
            for (int n; (n = samples.Read(buffer, 0, buffer.Length)) > 0;) all.AddRange(buffer.Take(n));
            var mono = new MonoDownmixer(reader.WaveFormat.SampleRate, reader.WaveFormat.Channels).Process(all.ToArray(), out _);
            var lang = Path.GetFileName(path)[..2];
            foreach (var hint in new[] { lang, null })
            {
                var (heard, detected) = await HearAsync(cfg, key, mono, new AsrRequest(hint) { Model = cfg.Send.PreviewAsrModel });
                Console.WriteLine($"{Path.GetFileName(path)} {cfg.Send.PreviewAsrModel}{(hint == null ? "（自动语种）" : "")} {detected}: {heard}");
            }
        }
        return 0;
    }

    public static async Task<int> RunAsync(AppConfig cfg, string key, string outDir, bool previewOnly = false, string only = "")
    {
        if (previewOnly) return await PreviewAsync(cfg, key, outDir);
        Directory.CreateDirectory(outDir);
        var clone = cfg.CustomVoices.Where(v => v.IsClone).OrderByDescending(v => v.SampleVersion).FirstOrDefault();
        foreach (var (lang, text, native) in Cases.Where(c => only.Length == 0 || c.Lang == only))
        {
            Console.WriteLine($"\n==== {lang}  {text}");
            var voices = new List<(string Name, TtsVoice Voice)>
            {
                ("专属音色", new TtsVoice(VoiceCatalog.QwenAudio, native, 1.0, null, null)),
                ("专属音色+hint", new TtsVoice(VoiceCatalog.QwenAudio, native, 1.0, lang, null)),
                ("多语言女声+hint", new TtsVoice(VoiceCatalog.QwenAudio, "longanhuan_v3.1", 1.0, lang, null)),
                ("多语言男声+hint+口语指令", new TtsVoice(VoiceCatalog.QwenAudio, "xunanchuan_v3.1", 1.15, lang, "用轻松自然的口语说，像和朋友开黑聊天，不要播音腔。")),
                ("Qwen3 Ryan", new TtsVoice(VoiceCatalog.Qwen3, "Ryan", 1.0, lang, null)),
            };
            if (clone != null)
            {
                voices.Add(("个人音色", new TtsVoice(clone.Model, clone.Id, 1.0, null, null)));
                voices.Add(("个人音色+hint", new TtsVoice(clone.Model, clone.Id, 1.0, lang, null)));
            }
            foreach (var (name, voice) in voices)
            {
                try
                {
                    var (samples16k, ms) = await SpeakAsync(cfg, key, voice, text, Path.Combine(outDir, $"{lang}-{voices.FindIndex(v => v.Name == name)}.wav"));
                    Console.WriteLine($"  [{name}] 首包 {ms} ms，{samples16k.Length / 16000.0:F1} 秒");
                    foreach (var (model, hint) in new[] { ("fun-asr-realtime", (string?)lang), ("qwen3-asr-flash-realtime", null) })
                    {
                        var (heard, detected) = await HearAsync(cfg, key, samples16k, new AsrRequest(hint) { Model = model });
                        Console.WriteLine($"      {model}{(hint == null ? "（自动语种）" : "")} {detected}: {heard}");
                    }
                }
                catch (Exception ex) { Console.WriteLine($"  [{name}] 失败：{ex.Message}"); }
            }
            try
            {
                var id = await AsrVocabulary.CreateAsync(cfg.DashScope, key, cfg.DashScope.AsrModel, new Dictionary<string, int> { [lang == "ja" ? "アーマー" : lang == "ko" ? "아머" : "броня"] = 4 }, lang);
                Console.WriteLine($"  热词表可用（{id}）");
                await AsrVocabulary.DeleteAsync(cfg.DashScope, key, id);
            }
            catch (Exception ex) { Console.WriteLine($"  热词表失败：{ex.Message}"); }
        }
        return 0;
    }

    private static async Task<(float[] Samples16k, long FirstMs)> SpeakAsync(AppConfig cfg, string key, TtsVoice voice, string text, string path)
    {
        var svc = new DashScopeServices(cfg.DashScope, key, new Glossary());
        var all = new List<float>();
        long first = -1;
        await using var tts = svc.PrepareTts(voice);
        var sw = Stopwatch.StartNew();
        await tts.SpeakAsync(text, s => { if (first < 0) first = sw.ElapsedMilliseconds; all.AddRange(s); }, CancellationToken.None);
        using (var w = new WaveFileWriter(path, new WaveFormat(tts.SampleRate, 16, 1))) w.Write(PcmConvert.FloatToPcm16(all.ToArray()));
        var r = new LinearResampler(tts.SampleRate, 16000, 1);
        return (r.Process(all.ToArray()), first);
    }

    private static async Task<(string Text, string Detected)> HearAsync(AppConfig cfg, string key, float[] samples, AsrRequest request)
    {
        await using var s = DashScopeServices.StartAsr(cfg.DashScope, key, request);
        for (int off = 0; off < samples.Length; off += 1600)
        {
            s.Push(samples.AsSpan(off, Math.Min(1600, samples.Length - off)));
            await Task.Delay(40);
        }
        var text = await s.FinishAsync(CancellationToken.None);
        return (text, s.Language ?? "");
    }
}
