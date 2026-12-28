using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using NAudio.Wave;

/// <summary>
/// 边说边分段发送的实测：把录下的按键说话录音按真实语速推给识别，记下每次中间结果和时间，
/// 再用正式代码里的分段规则算：第一段什么时候能发、切成几段、发出去的段和整句终稿对不对得上。
///   GVT.Replay segments 录音目录 [--silence 200,300,400,700] [--min-seconds 4] [--since 20261226] [--out 目录]
///     加 --reuse 用上次记下的识别事件重算（不花钱）；加 --translate 300c 把这一档的分段译文和整句译文并排写出来（c = 逗号也切）。
/// </summary>
internal static class SegmentProbe
{
    public sealed record Event(int Ms, string Text, bool Final);
    public sealed record Run(string Clip, double Seconds, string Text, List<Event> Events);
    private sealed record Sent(int Ms, string Text, bool Matches);

    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, ISpeechServices services, string dir,
        int[] silences, double minSeconds, string since, string outDir, bool reuse, string translate, int parallel, int[] localPauses)
    {
        Directory.CreateDirectory(outDir);
        var clips = Directory.GetFiles(dir, "*-send-*.wav")
            .Where(f => string.CompareOrdinal(Path.GetFileName(f), since) >= 0 && (new FileInfo(f).Length - 44) / 32000.0 >= minSeconds)
            .OrderBy(f => f).ToList();
        Console.WriteLine($"{clips.Count} 段超过 {minSeconds} 秒的发送录音");

        string? vocabulary = null;
        if (!reuse && cfg.DashScope.UseAsrHotwords)
            vocabulary = await services.EnsureVocabularyAsync(glossary.HotwordsFor(Direction.ZhToEn), "zh");

        var all = new Dictionary<int, List<Run>>();
        foreach (var silence in silences)
        {
            var path = Path.Combine(outDir, $"events-{silence}.json");
            if (reuse && File.Exists(path)) { all[silence] = JsonSerializer.Deserialize<List<Run>>(File.ReadAllText(path))!; continue; }
            var gate = new SemaphoreSlim(parallel);
            var runs = await Task.WhenAll(clips.Select(async f =>
            {
                await gate.WaitAsync();
                try { return await RecordAsync(cfg, services, f, vocabulary, silence); }
                catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}：{ex.Message}"); return null; }
                finally { gate.Release(); }
            }));
            all[silence] = runs.Where(r => r != null).Select(r => r!).ToList();
            File.WriteAllText(path, JsonSerializer.Serialize(all[silence]));
            Console.WriteLine($"停顿 {silence} ms：录完 {all[silence].Count} 段");
        }

        var baseline = all.GetValueOrDefault(silences.Max())!.ToDictionary(r => r.Clip, r => Letters(r.Text));
        // 不同停顿阈值下整句认得不一样的录音，并排写出来看
        var texts = all.ToDictionary(p => p.Key, p => p.Value.ToDictionary(r => r.Clip, r => r.Text));
        File.WriteAllLines(Path.Combine(outDir, "finals.tsv"),
            new[] { "录音\t" + string.Join("\t", silences) }.Concat(baseline.Keys
                .Where(c => texts.Values.Where(t => t.ContainsKey(c)).Select(t => Letters(t[c])).Distinct().Count() > 1)
                .Select(c => c + "\t" + string.Join("\t", silences.Select(s => texts[s].GetValueOrDefault(c, ""))))),
            new UTF8Encoding(true));
        var detail = new StringBuilder("停顿\t逗号\t录音\t秒\t发送时刻ms\t段\t对得上\t整句终稿\n");
        Console.WriteLine("\n停顿ms 逗号切  分段的录音  发出段数  对不上  第一段比松键早(中位/最多)秒  终稿和最长停顿档不同");
        foreach (var silence in silences)
            foreach (var clauses in new[] { false, true })
            {
                int split = 0, segments = 0, wrong = 0;
                var early = new List<double>();
                foreach (var run in all[silence])
                {
                    var sent = Segment(run, clauses);
                    if (sent.Count == 0) continue;
                    split++;
                    segments += sent.Count;
                    wrong += sent.Count(s => !s.Matches);
                    early.Add(run.Seconds - sent[0].Ms / 1000.0);
                    foreach (var s in sent)
                        detail.AppendLine($"{silence}\t{(clauses ? "c" : "")}\t{run.Clip}\t{run.Seconds:F1}\t{s.Ms}\t{s.Text}\t{(s.Matches ? "" : "否")}\t{run.Text}");
                }
                early.Sort();
                int differs = all[silence].Count(r => baseline.TryGetValue(r.Clip, out var b) && b != Letters(r.Text));
                Console.WriteLine($"{silence,6} {(clauses ? "是" : "否"),4} {split,8}/{all[silence].Count,-4} {segments,6} {wrong,7}      " +
                                  $"{(early.Count == 0 ? 0 : early[early.Count / 2]),5:F1} / {(early.Count == 0 ? 0 : early[^1]),-5:F1}              {differs}");
            }
        File.WriteAllText(Path.Combine(outDir, "segments.tsv"), detail.ToString(), new UTF8Encoding(true));

        // 停顿改由本机语音检测判断（识别仍按最长停顿档跑，识别结果和现在完全一样）
        var longest = all[silences.Max()];
        var wavs = clips.ToDictionary(f => Path.GetFileNameWithoutExtension(f));
        Console.WriteLine("\n本机停顿ms 逗号切  分段的录音  发出段数  对不上  第一段比松键早(中位)秒   （识别按 " + silences.Max() + " ms）");
        foreach (var pause in localPauses)
        {
            var quiet = longest.Where(r => wavs.ContainsKey(r.Clip)).ToDictionary(r => r.Clip, r => Silences(cfg, wavs[r.Clip], pause));
            foreach (var clauses in new[] { false, true })
            {
                int split = 0, segments = 0, wrong = 0;
                var early = new List<double>();
                var lines = new StringBuilder();
                foreach (var run in longest)
                {
                    var sent = Segment(run, clauses, quiet.GetValueOrDefault(run.Clip));
                    if (sent.Count == 0) continue;
                    split++;
                    segments += sent.Count;
                    wrong += sent.Count(s => !s.Matches);
                    early.Add(run.Seconds - sent[0].Ms / 1000.0);
                    foreach (var s in sent) lines.AppendLine($"{run.Clip}\t{s.Ms}\t{s.Text}\t{(s.Matches ? "" : "否")}\t{run.Text}");
                }
                early.Sort();
                File.WriteAllText(Path.Combine(outDir, $"local-{pause}{(clauses ? "c" : "")}.tsv"), lines.ToString(), new UTF8Encoding(true));
                Console.WriteLine($"{pause,8} {(clauses ? "是" : "否"),5} {split,8}/{longest.Count,-4} {segments,6} {wrong,7}      {(early.Count == 0 ? 0 : early[early.Count / 2]),5:F1}");
            }
        }

        if (translate.Length > 0)
        {
            int silence = int.Parse(translate.TrimEnd('c'));
            await CompareAsync(services.Translator, all[silence], translate.EndsWith('c'), Path.Combine(outDir, $"translate-{translate}.tsv"));
        }
        return 0;
    }

    /// <summary>按真实语速推一段录音，记下每次识别结果和它到达的时间。</summary>
    private static async Task<Run> RecordAsync(AppConfig cfg, ISpeechServices services, string wav, string? vocabulary, int silence)
    {
        var samples = Read(wav);
        var asr = (ISentenceAsr)services.StartAsr(new AsrRequest("zh", null)
        {
            Model = cfg.Send.AsrModel, VocabularyId = vocabulary, MaxSentenceSilenceMs = silence,
        });
        var events = new List<Event>();
        var clock = Stopwatch.StartNew();
        string last = "";
        asr.Partial += t => { lock (events) { last = t; events.Add(new((int)clock.ElapsedMilliseconds, t, false)); } };
        asr.SentenceFinal += (_, _) => { lock (events) events.Add(new((int)clock.ElapsedMilliseconds, last, true)); };
        const int chunk = 1600;
        for (int off = 0; off < samples.Length; off += chunk)
        {
            asr.Push(samples.AsSpan(off, Math.Min(chunk, samples.Length - off)));
            var due = Math.Min(off + chunk, samples.Length) / 16.0;
            if (due > clock.ElapsedMilliseconds) await Task.Delay((int)(due - clock.ElapsedMilliseconds));
        }
        // 到这里相当于松键：之后到的识别结果不能再用来分段
        List<Event> held;
        lock (events) held = events.ToList();
        var text = await asr.FinishAsync(CancellationToken.None);
        await asr.DisposeAsync();
        return new Run(Path.GetFileNameWithoutExtension(wav), samples.Length / 16000.0, text, held);
    }

    /// <summary>和正式代码一样的分段过程：每来一次识别结果看有没有能发的。</summary>
    private static List<Sent> Segment(Run run, bool clauses, List<(int From, int To)>? quiet = null)
    {
        var sent = new List<Sent>();
        string consumed = "", previous = "", latest = "";
        int changedAt = 0, seen = 0;
        var final = Letters(run.Text);
        var end = (int)(run.Seconds * 1000);
        foreach (var e in run.Events.Append(new Event(end, "", false)))
        {
            // 本机停顿：在下一次识别结果到之前，静着且文字已经 StableMs 没变，就能发
            foreach (var (from, to) in quiet ?? [])
            {
                int at = Math.Max(from, changedAt + StableMs);
                if (at < seen || at >= Math.Min(e.Ms, to)) continue;
                var whole = TranslationChannel.RemoveSpokenPrefix(latest, consumed);
                Commit(at, TranslationChannel.PausedSegment(whole, "zh"), latest);
            }
            if (ReferenceEquals(e.Text, "") && e.Ms == end) break;
            if (e.Text != latest) { latest = e.Text; changedAt = e.Ms; }
            seen = e.Ms;
            var pending = TranslationChannel.RemoveSpokenPrefix(e.Text, consumed);
            var segment = TranslationChannel.NextSegment(pending, previous, "zh", e.Final, clauses);
            if (!e.Final) previous = pending;
            Commit(e.Ms, segment, e.Text);
        }
        return sent;

        void Commit(int ms, string segment, string current)
        {
            if (segment.Length == 0) return;
            var before = Letters(consumed).Length;
            var mine = Letters(segment);
            // 发出去的字应该原样出现在整句终稿的同一位置附近
            int from = Math.Max(0, before - 3);
            var at = from < final.Length ? final.IndexOf(mine, from, StringComparison.Ordinal) : -1;
            sent.Add(new(ms, segment, at >= 0 && at <= before + 3));
            consumed += segment;
            previous = TranslationChannel.RemoveSpokenPrefix(current, consumed);
        }
    }

    /// <summary>识别结果这么久没变，才认为它跟上了声音。</summary>
    private const int StableMs = 250;

    /// <summary>用语音检测找出录音里静了 pauseMs 以上的时段（起点是静满 pauseMs 的时刻）。</summary>
    private static List<(int From, int To)> Silences(AppConfig cfg, string wav, int pauseMs)
    {
        float[] samples = Read(wav);
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        using var detector = VoiceDetectorFactory.Create(cfg.Vad, root ?? AppContext.BaseDirectory, Console.WriteLine);
        var vad = new VadSegmenter(detector, cfg.Vad) { PauseMs = pauseMs };
        var result = new List<(int, int)>();
        int now = 0;
        int? since = null;
        void Speaking() { if (since is int s) result.Add((s, now)); since = null; }
        vad.SpeechPause += _ => since ??= now;
        vad.SpeechResume += Speaking;
        vad.SpeechStart += _ => Speaking();
        for (int off = 0; off < samples.Length; off += 512)
        {
            var n = Math.Min(512, samples.Length - off);
            now = (off + n) / 16;
            vad.Push(samples.AsSpan(off, n));
        }
        Speaking();
        return result;
    }

    private static float[] Read(string wav)
    {
        using var reader = new WaveFileReader(wav);
        var bytes = new byte[reader.Length];
        int n = reader.Read(bytes, 0, bytes.Length);
        var samples = new float[n / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return samples;
    }

    private static async Task CompareAsync(ITranslator translator, List<Run> runs, bool clauses, string path)
    {
        var gate = new SemaphoreSlim(6);
        var rows = await Task.WhenAll(runs.Select(async run =>
        {
            var sent = Segment(run, clauses);
            if (sent.Count == 0) return null;
            await gate.WaitAsync();
            try { return await RowAsync(run, sent); }
            finally { gate.Release(); }
        }));
        File.WriteAllText(path, "录音\t原文\t整句译文\t分段原文\t分段译文\n" + string.Concat(rows.Where(r => r != null)), new UTF8Encoding(true));
        Console.WriteLine("分段与整句译文对照：" + path);

        async Task<string> Translate(string text, List<string> context)
        {
            for (int attempt = 0; ; attempt++)
                try
                {
                    var r = await translator.TranslateAsync(text, Direction.ZhToEn, context, CancellationToken.None);
                    return r.Confidence == TranslationConfidence.High ? r.Text : $"{r.Text}〈{r.Confidence}〉";
                }
                catch (Exception) when (attempt < 2) { }
        }

        async Task<string> RowAsync(Run run, List<Sent> sent)
        {
            var parts = sent.Select(s => s.Text).ToList();
            var rest = TranslationChannel.RemoveSpokenPrefix(run.Text, string.Concat(parts)).Trim();
            if (rest.Any(char.IsLetterOrDigit)) parts.Add(rest);
            var context = new List<string>();
            var translations = new List<string>();
            foreach (var p in parts.Select(TranslationChannel.TrimStray))
            {
                translations.Add(await Translate(p, context));
                context.Add(p);
            }
            var whole = await Translate(run.Text, []);
            return $"{run.Clip}\t{run.Text}\t{whole}\t{string.Join(" | ", parts)}\t{string.Join(" | ", translations)}\n";
        }
    }

    private static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
