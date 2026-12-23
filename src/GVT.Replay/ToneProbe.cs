using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using NAudio.Wave;

/// <summary>
/// “语气跟着你走”的试听样品：用当前发给队友的声音，把几句喊话按“平常 / 快一点响一点 / 更快更响 / 加语气指令”各合成一遍。
///   GVT.Replay tone [--out 目录]
/// </summary>
internal static class ToneProbe
{
    private static readonly string[] Lines =
    {
        "Behind you! Behind you, turn around!",
        "He's one shot, push now, push now!",
        "I'm down, I'm down, get me up quick!",
    };

    public static async Task<int> RunAsync(AppConfig cfg, string outDir)
    {
        var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key");
        var dc = cfg.DashScope;
        var normal = cfg.Send.ToTts(dc.TtsModel);
        var variants = new (string Name, TtsVoice Voice)[]
        {
            ("1 平常", normal),
            ("2 快一点响一点", normal with { Rate = normal.Rate * 1.15, Volume = 70 }),
            ("3 更快更响", normal with { Rate = normal.Rate * 1.3, Volume = 85 }),
            ("4 加语气指令", normal with { Rate = normal.Rate * 1.1, Volume = 70, Instruction = "Speak urgently and loudly, like shouting a warning to your teammates in a firefight." }),
        };
        Directory.CreateDirectory(outDir);
        foreach (var (name, voice) in variants)
        {
            var all = new List<float>();
            foreach (var line in Lines)
            {
                await using var tts = CosyVoiceSession.Prepare(dc, key, voice);
                await tts.SpeakAsync(line, s => all.AddRange(s), CancellationToken.None);
                all.AddRange(new float[dc.TtsSampleRate * 2 / 5]);
            }
            using var w = new WaveFileWriter(Path.Combine(outDir, name + ".wav"), new WaveFormat(dc.TtsSampleRate, 16, 1));
            w.Write(PcmConvert.FloatToPcm16(all.ToArray()));
            Console.WriteLine($"{name}.wav  {all.Count / (double)dc.TtsSampleRate:F1} 秒");
        }
        Console.WriteLine($"声音 {normal.Model} 语速 {normal.Rate:F2}，写到 {Path.GetFullPath(outDir)}");
        return 0;
    }
}
