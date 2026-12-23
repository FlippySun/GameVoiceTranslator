using System.Text;
using System.Text.RegularExpressions;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using NAudio.Wave;

/// <summary>
/// 把队友的游戏 ID 写进接收识别的场景说明，值不值：叫名字的句子认得更准吗？别的句子里会不会凭空冒出名字？
/// 名字只从命令行传入。同一段录音带 / 不带名单各识别一遍；原记录和“不带”的差别就是两次识别本来的波动。
/// </summary>
static class NamesProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, string key, string dir, string[] names, int others, string outPath)
    {
        if (names.Length == 0) { Console.WriteLine("用法：names --names a,b [--others 300]"); return 1; }
        var named = new Regex(@"\b(" + string.Join("|", names.Select(Regex.Escape)) + @")('?s)?\b", RegexOptions.IgnoreCase);
        var clips = Directory.GetFiles(dir, "*.wav").Where(f => !f.Contains("-send-"))
            .Select(f => (Wav: f, Text: File.Exists(Path.ChangeExtension(f, ".txt")) ? File.ReadAllText(Path.ChangeExtension(f, ".txt")).Trim() : ""))
            .ToList();
        var withName = clips.Where(c => named.IsMatch(c.Text)).ToList();
        var rnd = new Random(1);
        var rest = clips.Where(c => !named.IsMatch(c.Text)).OrderBy(_ => rnd.Next()).Take(others).ToList();
        var context = $"Team voice chat in a multiplayer game. Player names you may hear: {string.Join(", ", names)}.";
        Console.WriteLine($"叫到名字的 {withName.Count} 段，其他随机 {rest.Count} 段\n场景说明：{context}");

        var gate = new SemaphoreSlim(8);
        async Task<string> Recognize(float[] pcm, string? ctx)
        {
            await gate.WaitAsync();
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        await using var s = DashScopeServices.StartAsr(cfg.DashScope, key, new AsrRequest(null, ctx) { Model = cfg.Receive.AsrModel }, _ => { });
                        for (int off = 0; off < pcm.Length; off += 1600) s.Push(pcm.AsSpan(off, Math.Min(1600, pcm.Length - off)));
                        return (await s.FinishAsync(CancellationToken.None)).Trim();
                    }
                    catch (Exception) when (attempt < 3) { await Task.Delay(2000 * (attempt + 1)); }
                }
            }
            catch (Exception ex) { return "<错误 " + ex.Message.Split('\n')[0] + ">"; }
            finally { gate.Release(); }
        }

        var rows = await Task.WhenAll(withName.Concat(rest).Select(async c =>
        {
            var pcm = Load(c.Wav);
            var a = Recognize(pcm, null);
            var b = Recognize(pcm, context);
            return (c.Text, Plain: await a, Hinted: await b, Named: named.IsMatch(c.Text), File: Path.GetFileName(c.Wav));
        }));

        var errors = rows.Count(r => r.Plain.StartsWith("<错误") || r.Hinted.StartsWith("<错误"));
        var ok = rows.Where(r => !r.Plain.StartsWith("<错误") && !r.Hinted.StartsWith("<错误")).ToList();
        int Names(string s) => named.Matches(s).Count;
        var n = ok.Where(r => r.Named).ToList();
        var o = ok.Where(r => !r.Named).ToList();
        Console.WriteLine($"识别失败 {errors}");
        Console.WriteLine($"叫到名字的句子：认出名字次数 原记录 {n.Sum(r => Names(r.Text))} / 不带名单 {n.Sum(r => Names(r.Plain))} / 带名单 {n.Sum(r => Names(r.Hinted))}");
        var invented = o.Where(r => Names(r.Hinted) > Names(r.Plain)).ToList();
        Console.WriteLine($"其他句子：带名单后多出名字 {invented.Count} / {o.Count}（不带名单自己出现名字 {o.Count(r => Names(r.Plain) > 0)}）");
        Console.WriteLine($"文字差别：不带名单 vs 原记录 {o.Count(r => Norm(r.Plain) != Norm(r.Text))}，带名单 vs 原记录 {o.Count(r => Norm(r.Hinted) != Norm(r.Text))}，带 vs 不带 {o.Count(r => Norm(r.Hinted) != Norm(r.Plain))}");
        Console.WriteLine($"空结果：不带名单 {ok.Count(r => r.Plain.Length == 0)}，带名单 {ok.Count(r => r.Hinted.Length == 0)}");

        using (var w = new StreamWriter(outPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("clip\tnamed\toriginal\tplain\thinted");
            foreach (var r in rows) w.WriteLine($"{r.File}\t{r.Named}\t{Clean(r.Text)}\t{Clean(r.Plain)}\t{Clean(r.Hinted)}");
        }
        Console.WriteLine("\n-- 叫到名字、两次结果不同 --");
        foreach (var r in n.Where(r => Norm(r.Plain) != Norm(r.Hinted)).Take(25)) Console.WriteLine($"  原 {r.Text}\n  无 {r.Plain}\n  带 {r.Hinted}");
        Console.WriteLine("\n-- 其他句子里凭空多出名字 --");
        foreach (var r in invented.Take(15)) Console.WriteLine($"  无 {r.Plain}\n  带 {r.Hinted}");
        return 0;
    }

    private static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static float[] Load(string wav)
    {
        using var r = new WaveFileReader(wav);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var samples = new float[n / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return samples;
    }
}
