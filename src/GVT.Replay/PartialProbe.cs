using System.Diagnostics;
using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using NAudio.Wave;

/// <summary>
/// 说话过程中浮窗显示的文字准不准：用真实录音按真实语速推流，记下每一刻“界面上会显示什么”，和这句的最终结果比。
/// 两类方案：
///   流式（stream）：识别服务边听边给的中间结果，就是现在的做法；
///   整段重识别（rerec）：说话中每隔一段时间把“到目前为止的全部录音”整段识别一次，显示最新返回的结果。
/// 指标（只统计按着键、已经开始显示文字的时刻，每 250 ms 采样一次）：
///   错字率   显示的文字和最终结果开头部分的差异 / 显示的字数（越低越好）
///   明显错   错字率 > 30% 的采样占比（就是“整句意思都不对”的时候）
///   改字     后一次显示把前一次已显示的字改掉的字数 / 最终字数（“跳来跳去”）
///   跟上     松键那一刻显示的字数 / 最终字数
///   首字     第一次显示文字的时刻（毫秒）
/// </summary>
static class PartialProbe
{
    public sealed record Variant(string Name, bool Rerec, string Model, bool Vocab = false, bool Hot = false, int IntervalMs = 500, bool Hybrid = false);

    public static readonly Variant[] All =
    {
        new("fun", false, "fun-asr-realtime", Vocab: true),
        new("funnv", false, "fun-asr-realtime"),
        new("q3rt", false, "qwen3-asr-flash-realtime"),
        new("msg", false, "qwen-audio-3.1-asr-flash-message", Hot: true),
        new("rr-fun", true, "fun-asr-realtime", Vocab: true),
        new("rr-q3", true, "qwen3-asr-flash"),
        new("rr-msg", true, "qwen-audio-3.1-asr-flash-message", Hot: true),
        new("rr-fun300", true, "fun-asr-realtime", Vocab: true, IntervalMs: 300),
        new("hy-fun", true, "fun-asr-realtime", Vocab: true, Hybrid: true),
    };

    private sealed record Clip(string Name, string Reference, float[] Samples);
    private sealed record Shown(double Ms, string Text);

    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, string key, string dir, string[] names, int limit, int parallel, string outPath)
    {
        var variants = All.Where(v => names.Length == 0 || names.Contains(v.Name)).ToArray();
        var clips = Directory.GetFiles(dir, "*-send-*.wav").OrderByDescending(f => f)
            .Select(Load).Where(c => c.Samples.Length >= 16000 * 1.5 && c.Samples.Length <= 16000 * 10 && Norm(c.Reference).Length >= 4)
            .Take(limit).ToList();
        var hot = glossary.HotwordsFor(Direction.ZhToEn);
        var vocab = await AsrVocabulary.EnsureAsync(cfg.DashScope, key, hot, "zh");
        Console.WriteLine($"{clips.Count} 段我说的话，方案：{string.Join(", ", variants.Select(v => v.Name))}；热词表 {(vocab != null ? "已就绪" : "无")}");

        var results = new Dictionary<(string, string), List<Shown>>();
        var sem = new SemaphoreSlim(parallel);
        var jobs = (from c in clips from v in variants select Task.Run(async () =>
        {
            await sem.WaitAsync();
            try
            {
                var shown = await SimulateAsync(cfg.DashScope, key, c, v, hot, vocab);
                lock (results) results[(c.Name, v.Name)] = shown;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n{v.Name} {c.Name} 出错：{ex.Message.Split('\n')[0]}");
                lock (results) results[(c.Name, v.Name)] = new();
            }
            finally { sem.Release(); }
        })).ToList();
        while (jobs.Any(j => !j.IsCompleted))
        {
            await Task.WhenAny(Task.WhenAll(jobs), Task.Delay(5000));
            Console.Write($"\r  {jobs.Count(j => j.IsCompleted)}/{jobs.Count}");
        }
        Console.WriteLine();

        using (var w = new StreamWriter(outPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("clip\tvariant\tms\ttext\treference");
            foreach (var c in clips)
                foreach (var v in variants)
                    foreach (var s in results[(c.Name, v.Name)])
                        w.WriteLine($"{c.Name}\t{v.Name}\t{s.Ms:F0}\t{s.Text.Replace('\t', ' ')}\t{c.Reference.Replace('\t', ' ')}");
        }
        Console.WriteLine("逐次显示记录：" + outPath);

        PrintHeader();
        foreach (var v in variants)
            Score(v.Name, clips.Select(c => (c.Samples.Length / 16.0, c.Reference, results[(c.Name, v.Name)])).ToList());
        return 0;
    }

    /// <summary>用 partial-probe 存下的逐次显示记录离线重算指标，并试几种显示处理（不再调用接口）。</summary>
    public static int Rescore(string tsv, string dir)
    {
        var rows = File.ReadAllLines(tsv).Skip(1).Select(l => l.Split('\t')).Where(p => p.Length >= 5).ToList();
        var dur = rows.Select(p => p[0]).Distinct().ToDictionary(n => n, n => Load(Path.Combine(dir, n + ".wav")).Samples.Length / 16.0);
        PrintHeader();
        foreach (var g in rows.GroupBy(p => p[1]))
        {
            var clips = g.GroupBy(p => p[0]).Select(c => (dur[c.Key], c.First()[4], c.Select(p => new Shown(double.Parse(p[2]), p[3])).ToList())).ToList();
            Score(g.Key, clips);
            Score(g.Key + "+稳定2", clips.Select(c => (c.Item1, c.Item2, Stable(c.Item3, 2))).ToList());
            Score(g.Key + "+稳定3", clips.Select(c => (c.Item1, c.Item2, Stable(c.Item3, 3))).ToList());
        }
        return 0;
    }

    /// <summary>只显示最近 k 次结果都一致的开头部分。</summary>
    private static List<Shown> Stable(List<Shown> shown, int k)
    {
        var o = new List<Shown>();
        for (int i = 0; i < shown.Count; i++)
        {
            var t = shown[i].Text;
            for (int j = Math.Max(0, i - k + 1); j < i; j++) t = AgreedPrefix(t, shown[j].Text);
            o.Add(new Shown(shown[i].Ms, t));
        }
        return o;
    }

    /// <summary>a 里和 b 一致（忽略标点空格大小写）的开头部分，保留 a 的原样（含标点）。</summary>
    internal static string AgreedPrefix(string a, string b)
    {
        int j = 0, end = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (!char.IsLetterOrDigit(a[i])) { if (end == i) end = i + 1; continue; }
            while (j < b.Length && !char.IsLetterOrDigit(b[j])) j++;
            if (j >= b.Length || char.ToLowerInvariant(b[j]) != char.ToLowerInvariant(a[i])) break;
            j++;
            end = i + 1;
        }
        return a[..end];
    }

    private static void PrintHeader() => Console.WriteLine("\n方案            错字率  明显错  改字   跟上   首字ms");

    private static void Score(string name, List<(double EndMs, string Reference, List<Shown> Shown)> clips)
    {
        {
            double cer = 0, bad = 0, rewrite = 0, cover = 0, first = 0;
            int samples = 0, n = 0, firstN = 0;
            foreach (var (endMs, reference, shown) in clips)
            {
                var r = Norm(reference);
                for (double t = 250; t <= endMs; t += 250)
                {
                    var d = Norm(shown.LastOrDefault(s => s.Ms <= t)?.Text ?? "");
                    if (d.Length == 0) continue;
                    double e = PrefixDistance(d, r) / (double)d.Length;
                    cer += e;
                    if (e > 0.3) bad++;
                    samples++;
                }
                string prev = "";
                int rw = 0;
                foreach (var s in shown.Where(s => s.Ms <= endMs))
                {
                    var cur = Norm(s.Text);
                    rw += prev.Length - CommonPrefix(prev, cur);
                    prev = cur;
                }
                rewrite += rw / (double)r.Length;
                cover += Math.Min(1.0, Norm(shown.LastOrDefault(s => s.Ms <= endMs)?.Text ?? "").Length / (double)r.Length);
                var f = shown.FirstOrDefault(s => Norm(s.Text).Length > 0);
                if (f != null) { first += f.Ms; firstN++; }
                n++;
            }
            Console.WriteLine($"{name,-14} {cer / Math.Max(1, samples),6:P0} {bad / Math.Max(1, samples),7:P0} {rewrite / Math.Max(1, n),6:P0} {cover / Math.Max(1, n),6:P0} {first / Math.Max(1, firstN),7:F0}");
        }
    }

    /// <summary>按真实语速推一遍，返回界面上依次显示过的文字（时间从开始按键算）。</summary>
    private static async Task<List<Shown>> SimulateAsync(DashScopeConfig dc, string key, Clip c, Variant v, Dictionary<string, int> hot, string? vocab)
    {
        var shown = new List<Shown>();
        var sw = Stopwatch.StartNew();
        void Show(string text) { lock (shown) shown.Add(new Shown(sw.Elapsed.TotalMilliseconds, text)); }
        AsrRequest Req() => new("zh")
        {
            Model = v.Model,
            VocabularyId = v.Vocab ? vocab : null,
            Hotwords = v.Hot ? hot : null,
            MaxSentenceSilenceMs = v.Model.StartsWith("fun-asr") ? 700 : null,
        };

        const int chunk = 1600;
        if (!v.Rerec)
        {
            await using var s = DashScopeServices.StartAsr(dc, key, Req());
            s.Partial += Show;
            for (int off = 0; off < c.Samples.Length; off += chunk)
            {
                s.Push(c.Samples.AsSpan(off, Math.Min(chunk, c.Samples.Length - off)));
                await Task.Delay(100);
            }
            try { await s.FinishAsync(CancellationToken.None); } catch { }
            lock (shown) return shown.ToList();
        }

        // 整段重识别：每 IntervalMs 发起一次（同时最多 2 个在途），只显示比已显示的更新的结果
        IAsrSession? live = null;
        string livePartial = "";
        long lastShownStart = -1;
        string lastRerec = "";
        int lastRerecSamples = 0;
        if (v.Hybrid)
        {
            // 混合：整段重识别结果做“前面已确认的部分”，后面还没被重识别覆盖的尾巴用流式中间结果补上
            live = DashScopeServices.StartAsr(dc, key, Req());
            live.Partial += t =>
            {
                lock (shown) livePartial = t;
                Show(Merge(lastRerec, t));
            };
        }
        var inflight = new List<Task>();
        int pushed = 0;
        double nextAt = v.IntervalMs;
        for (int off = 0; off < c.Samples.Length; off += chunk)
        {
            int len = Math.Min(chunk, c.Samples.Length - off);
            live?.Push(c.Samples.AsSpan(off, len));
            pushed = off + len;
            await Task.Delay(100);
            inflight.RemoveAll(t => t.IsCompleted);
            if (sw.Elapsed.TotalMilliseconds >= nextAt && inflight.Count < 2 && pushed >= 8000)
            {
                nextAt = sw.Elapsed.TotalMilliseconds + v.IntervalMs;
                var audio = c.Samples.AsSpan(0, pushed).ToArray();
                long started = (long)sw.Elapsed.TotalMilliseconds;
                inflight.Add(Task.Run(async () =>
                {
                    await using var s = DashScopeServices.StartAsr(dc, key, Req() with { MaxSentenceSilenceMs = null });
                    s.Push(audio);
                    string text;
                    try { text = (await s.FinishAsync(CancellationToken.None)).Trim(); } catch { return; }
                    lock (shown)
                    {
                        if (started <= lastShownStart) return;
                        lastShownStart = started;
                        lastRerec = text;
                        lastRerecSamples = audio.Length;
                    }
                    Show(v.Hybrid ? Merge(text, livePartial) : text);
                }));
            }
        }
        await Task.WhenAll(inflight);
        if (live != null) { try { await live.FinishAsync(CancellationToken.None); } catch { } await live.DisposeAsync(); }
        lock (shown) return shown.ToList();
    }

    /// <summary>重识别结果 + 流式结果里超出它的尾巴（按字数对齐）。</summary>
    internal static string Merge(string rerec, string stream)
    {
        if (rerec.Length == 0) return stream;
        int have = rerec.Count(char.IsLetterOrDigit), i = 0, seen = 0;
        while (i < stream.Length && seen < have) { if (char.IsLetterOrDigit(stream[i])) seen++; i++; }
        return seen < have ? rerec : rerec + stream[i..];
    }

    private static Clip Load(string wav)
    {
        using var r = new WaveFileReader(wav);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var samples = new float[n / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        var txt = Path.ChangeExtension(wav, ".txt");
        return new Clip(Path.GetFileNameWithoutExtension(wav), File.Exists(txt) ? File.ReadAllText(txt).Trim() : "", samples);
    }

    private static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static int CommonPrefix(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        return i;
    }

    /// <summary>d 和 r 的某个开头部分之间最小的编辑距离（显示的是“说到一半”的文字，只和最终结果的前面比）。</summary>
    internal static int PrefixDistance(string d, string r)
    {
        var prev = new int[r.Length + 1];
        var cur = new int[r.Length + 1];
        for (int j = 0; j <= r.Length; j++) prev[j] = j;
        for (int i = 1; i <= d.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= r.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (d[i - 1] == r[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev.Min();
    }
}
