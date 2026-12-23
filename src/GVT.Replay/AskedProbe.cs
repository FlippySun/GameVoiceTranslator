using GVT.Core.Pipeline;

/// <summary>
/// 用录下的队友文字检查“问你的话”提醒得准不准：提醒占比，和随机抽的若干条提醒内容（人工看误报）。
///   GVT.Replay asked [--names a,b] [--sample 100] [--utt 目录]
/// </summary>
internal static class AskedProbe
{
    public static int Run(string utteranceDir, IReadOnlyList<string> names, int sample)
    {
        var texts = Directory.EnumerateFiles(utteranceDir, "*-recv-*.txt")
            .Select(f => File.ReadAllText(f).Trim())
            .Where(t => t.Any(char.IsAsciiLetter) && !TranslationChannel.IsNoise(t) && !TranslationChannel.IsBackchannel(t))
            .ToList();
        var hits = texts.Where(t => AddressedToMe.Check(t, names)).ToList();
        Console.WriteLine($"{texts.Count} 句队友英文，提醒 {hits.Count} 句（{100.0 * hits.Count / Math.Max(1, texts.Count):F1}%）");
        var picked = hits.ToArray();
        new Random(1).Shuffle(picked);
        int n = 0;
        foreach (var t in picked.Take(sample)) Console.WriteLine($"{++n,3}. {t}");
        return 0;
    }
}
