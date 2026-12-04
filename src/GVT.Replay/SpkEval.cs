using System.Diagnostics;
using GVT.Core.Audio;
using GVT.Core.Speakers;
using NAudio.Wave;

/// <summary>
/// 区分队友（声纹聚类）的离线评估：
///   spk-eval &lt;模型.onnx&gt; --lab voice-lab --utt &lt;utterances 目录&gt; [--session 20261128] [--threshold 0.5]
/// 1) voice-lab 里每个文件是一种已知音色，切成 2 秒一段：同音色 / 不同音色的相似度分布，以及按阈值聚类的纯度；
/// 2) 我自己的录音（send）都是同一个人：和队友录音（recv）比，看同一人 / 不同人能不能分开；
/// 3) 某一天队友的真实录音：聚出几个人、相邻两句（间隔 4 秒内）被分到同一人的比例、算一句要多久。
/// </summary>
static class SpkEval
{
    public static int Run(string model, string? labDir, string? uttDir, string? session, float threshold)
    {
        using var emb = new SpeakerEmbedder(model);
        Console.WriteLine($"模型：{Path.GetFileName(model)}（{emb.Dimension} 维）");

        if (labDir != null && Directory.Exists(labDir))
        {
            var chunks = new List<(int Voice, float[] E)>();
            int voice = 0;
            foreach (var f in Directory.GetFiles(labDir, "*.wav").OrderBy(f => f))
            {
                var pcm = Load16k(f);
                for (int off = 0; off + 32000 <= pcm.Length && chunks.Count(c => c.Voice == voice) < 6; off += 32000)
                    if (emb.Embed(pcm.AsSpan(off, 32000)) is { } e) chunks.Add((voice, e));
                voice++;
            }
            var same = new List<float>(); var diff = new List<float>();
            for (int i = 0; i < chunks.Count; i++)
                for (int j = i + 1; j < chunks.Count; j++)
                    (chunks[i].Voice == chunks[j].Voice ? same : diff).Add(SpeakerEmbedder.Cosine(chunks[i].E, chunks[j].E));
            Console.WriteLine($"\n[已知音色] {voice} 种音色、{chunks.Count} 段");
            PrintDist("同一音色", same);
            PrintDist("不同音色", diff);
            Console.WriteLine($"  按阈值 {threshold:F2} 分开的错误率：同音色被分开 {same.Count(s => s < threshold) * 100.0 / same.Count:F1}%，不同音色被当成同一人 {diff.Count(s => s >= threshold) * 100.0 / diff.Count:F1}%");
            var cl = new SpeakerClusterer(threshold, 12);
            var order = chunks.Select((c, i) => (c, i)).OrderBy(x => (x.i * 7919) % chunks.Count).ToList(); // 打乱顺序
            var assigned = order.Select(x => (x.c.Voice, Label: cl.Assign(x.i, x.c.E).Speaker ?? "?")).ToList();
            double purity = assigned.GroupBy(a => a.Label).Sum(g => g.GroupBy(a => a.Voice).Max(v => v.Count())) / (double)assigned.Count;
            Console.WriteLine($"  在线聚类：聚出 {cl.Speakers.Count} 人（实际 {voice} 种），纯度 {purity:P1}");
        }

        if (uttDir != null && Directory.Exists(uttDir))
        {
            var files = Directory.GetFiles(uttDir, "*.wav").OrderBy(f => f).ToList();
            var send = files.Where(f => f.Contains("-send-")).Take(150).ToList();
            var recvAll = files.Where(f => f.Contains("-recv-")).ToList();
            var sendE = send.Select(f => emb.Embed(Load16k(f))).Where(e => e != null).Select(e => e!).ToList();
            var otherE = recvAll.Where((_, i) => i % 17 == 0).Take(150).Select(f => emb.Embed(Load16k(f))).Where(e => e != null).Select(e => e!).ToList();
            var same = new List<float>(); var diff = new List<float>();
            for (int i = 0; i < sendE.Count; i++)
                for (int j = i + 1; j < sendE.Count; j++) same.Add(SpeakerEmbedder.Cosine(sendE[i], sendE[j]));
            foreach (var a in sendE) foreach (var b in otherE) diff.Add(SpeakerEmbedder.Cosine(a, b));
            Console.WriteLine($"\n[我自己 vs 队友] 我的录音 {sendE.Count} 段、队友录音 {otherE.Count} 段");
            PrintDist("我 vs 我（同一人）", same);
            PrintDist("我 vs 队友（不同人）", diff);

            var recv = recvAll.Where(f => session == null || Path.GetFileName(f).StartsWith(session)).ToList();
            var cl = new SpeakerClusterer(threshold);
            var labels = new List<(DateTime T, string? L, string Text)>();
            var sw = new Stopwatch(); int n = 0; double seconds = 0;
            foreach (var f in recv)
            {
                var pcm = Load16k(f);
                sw.Start();
                var e = emb.Embed(pcm, out var voicedSec);
                sw.Stop();
                seconds += pcm.Length / 16000.0;
                var name = Path.GetFileNameWithoutExtension(f);
                var t = DateTime.ParseExact(name[..15], "yyyyMMdd-HHmmss", null);
                var txtPath = Path.ChangeExtension(f, ".txt");
                var text = File.Exists(txtPath) ? File.ReadAllText(txtPath) : "";
                if (e == null) { labels.Add((t, null, text)); continue; }
                n++;
                labels.Add((t, cl.Assign(n, e, canCreate: voicedSec >= 1.5).Speaker, text));
            }
            var known = labels.Where(l => l.L != null).ToList();
            Console.WriteLine($"\n[队友真实录音] {recv.Count} 句（{seconds / 60:F0} 分钟），太短不判断 {labels.Count - known.Count} 句；平均每句算声纹 {sw.Elapsed.TotalMilliseconds / Math.Max(1, n):F0} ms");
            foreach (var g in known.GroupBy(l => l.L).OrderByDescending(g => g.Count()))
                Console.WriteLine($"  队友 {g.Key}：{g.Count()} 句（{g.Count() * 100.0 / known.Count:F0}%）  例：{string.Join(" / ", g.Where(x => x.Text.Length > 12).Take(3).Select(x => x.Text.Length > 40 ? x.Text[..40] + "…" : x.Text))}");
            int pairs = 0, sameLabel = 0;
            for (int i = 1; i < known.Count; i++)
                if ((known[i].T - known[i - 1].T).TotalSeconds <= 4) { pairs++; if (known[i].L == known[i - 1].L) sameLabel++; }
            Console.WriteLine($"  间隔 4 秒内的相邻两句：{pairs} 对，分到同一人 {sameLabel * 100.0 / Math.Max(1, pairs):F0}%");
        }
        return 0;
    }

    static void PrintDist(string name, List<float> v)
    {
        if (v.Count == 0) { Console.WriteLine($"  {name}：没有数据"); return; }
        v.Sort();
        float P(double p) => v[(int)Math.Min(v.Count - 1, p * v.Count)];
        Console.WriteLine($"  {name}：{v.Count} 对，P10 {P(0.1):F2}  中位 {P(0.5):F2}  P90 {P(0.9):F2}");
    }

    static float[] Load16k(string path)
    {
        using var r = new AudioFileReader(path);
        var buf = new List<float>();
        var block = new float[r.WaveFormat.SampleRate * r.WaveFormat.Channels];
        int got;
        while ((got = r.Read(block, 0, block.Length)) > 0) buf.AddRange(block.Take(got));
        if (r.WaveFormat.SampleRate == 16000 && r.WaveFormat.Channels == 1) return buf.ToArray();
        return new MonoDownmixer(r.WaveFormat.SampleRate, r.WaveFormat.Channels).Process(buf.ToArray(), out _);
    }
}
