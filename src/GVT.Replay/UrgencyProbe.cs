using GVT.Core;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;
using NAudio.Wave;

/// <summary>
/// 用本机录下的“按住说话”录音统计语气判断：按局回放，看多少句会被当成急。只在本机算，不联网。
///   GVT.Replay urgency [--list 20]
/// </summary>
internal static class UrgencyProbe
{
    public static int Run(string[] args)
    {
        var at = Array.IndexOf(args, "--list");
        int list = at >= 0 && at + 1 < args.Length ? int.Parse(args[at + 1]) : 0;
        var dir = Path.Combine(Log.LogDirectory, "utterances");
        var sessions = Directory.EnumerateFiles(Log.LogDirectory, "latency-*.csv")
            .Select(f => HistoryLog.ParseStamp(Path.GetFileNameWithoutExtension(f)["latency-".Length..]))
            .Where(t => t != null).Select(t => t!.Value).Order().ToList();

        var meter = new UrgencyMeter();
        DateTime current = default;
        int total = 0, urgent = 0, judged = 0;
        var levels = new Dictionary<DateTime, List<double>>();
        var picked = new List<string>();
        var rates = new List<double>();
        foreach (var f in Directory.EnumerateFiles(dir, "*-send-*.wav").Order())
        {
            var parts = Path.GetFileNameWithoutExtension(f).Split('-');
            if (parts.Length != 4 || HistoryLog.ParseStamp(parts[0] + "-" + parts[1]) is not { } time) continue;
            var session = sessions.LastOrDefault(t => t <= time);
            if (session != current) { current = session; meter = new UrgencyMeter(); }
            var txt = Path.ChangeExtension(f, ".txt");
            var text = File.Exists(txt) ? File.ReadAllText(txt).Trim() : "";
            if (!text.Any(c => TextUtil.IsCjk(c))) continue;

            using var reader = new AudioFileReader(f);
            var pcm = new float[reader.Length / 4];
            int n = reader.Read(pcm, 0, pcm.Length);
            var s = UrgencyMeter.Measure(new ArraySegment<float>(pcm, 0, n), text);
            total++;
            bool isUrgent = meter.IsUrgent(s);
            meter.Learn(s);
            if (!levels.TryGetValue(session, out var l)) levels[session] = l = new();
            l.Add(s.LevelDb);
            if (s.Rate > 0) rates.Add(s.Rate);
            judged++;
            if (isUrgent) { urgent++; picked.Add($"{s.LevelDb,6:F1} dB  {s.Rate,4:F1} 字/秒  {text}"); }
        }

        Console.WriteLine($"按住说话 {total} 句，判为急 {urgent} 句（{urgent * 100.0 / Math.Max(1, judged):F1}%）");
        var all = levels.Values.SelectMany(v => v).Order().ToList();
        if (all.Count > 0)
            Console.WriteLine($"音量分位：10% {all[all.Count / 10]:F1}  50% {all[all.Count / 2]:F1}  90% {all[all.Count * 9 / 10]:F1} dB");
        var medians = levels.Where(p => p.Value.Count >= 8).Select(p => p.Value.Order().ElementAt(p.Value.Count / 2)).Order().ToList();
        if (medians.Count > 0)
            Console.WriteLine($"{medians.Count} 局（每局 ≥8 句）的音量中位数：最低 {medians[0]:F1}，最高 {medians[^1]:F1} dB");
        rates.Sort();
        if (rates.Count > 0)
            Console.WriteLine($"语速分位：10% {rates[rates.Count / 10]:F1}  50% {rates[rates.Count / 2]:F1}  90% {rates[rates.Count * 9 / 10]:F1} 字/秒");
        foreach (var line in picked.OrderBy(_ => Random.Shared.Next()).Take(list)) Console.WriteLine(line);
        return 0;
    }
}
