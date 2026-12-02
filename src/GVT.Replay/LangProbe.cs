using System.Collections.Concurrent;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using NAudio.Wave;

/// <summary>
/// 队友语音的语种误判：同一段录音分别用“自动判断语种”和“指定英文”识别，并排输出，看自动判断把多少英文认成了中文或别的语言。
/// </summary>
static class LangProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, string key, string dir, string prefix, string outPath, int parallel)
    {
        var files = Directory.GetFiles(dir, prefix + "*-recv-*.wav").OrderBy(f => f).ToList();
        var model = cfg.Receive.AsrModel;
        var rows = new ConcurrentBag<string>();
        var sem = new SemaphoreSlim(parallel);
        int done = 0;
        await Task.WhenAll(files.Select(f => Task.Run(async () =>
        {
            await sem.WaitAsync();
            try
            {
                var pcm = Load(f);
                if (pcm.Length < 3200) return;
                var auto = Recognize(cfg, key, model, null, pcm);
                var en = Recognize(cfg, key, model, "en", pcm);
                var (at, al) = await auto;
                var (et, _) = await en;
                rows.Add(string.Join('\t', Path.GetFileNameWithoutExtension(f), al ?? "", Clean(at), Clean(et)));
                if (Interlocked.Increment(ref done) % 100 == 0) Console.WriteLine($"{done}/{files.Count}");
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}: {ex.Message}"); }
            finally { sem.Release(); }
        })));
        File.WriteAllLines(outPath, new[] { "clip\tauto_lang\tauto_text\ten_text" }.Concat(rows.OrderBy(r => r)), new System.Text.UTF8Encoding(true));
        Console.WriteLine($"{rows.Count} 段 → {outPath}");
        foreach (var g in rows.GroupBy(r => r.Split('\t')[1]).OrderByDescending(g => g.Count())) Console.WriteLine($"  {g.Key}: {g.Count()}");
        return 0;
    }

    private static async Task<(string Text, string? Lang)> Recognize(AppConfig cfg, string key, string model, string? lang, float[] pcm)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await using var s = DashScopeServices.StartAsr(cfg.DashScope, key, new AsrRequest(lang) { Model = model });
                s.Push(pcm);
                var t = await s.FinishAsync(CancellationToken.None);
                return (t.Trim(), s.Language);
            }
            catch when (attempt < 2) { await Task.Delay(500); }
        }
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static float[] Load(string wav)
    {
        using var r = new WaveFileReader(wav);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        var s = new float[n / 2];
        for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return s;
    }
}
