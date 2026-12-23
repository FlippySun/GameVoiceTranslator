using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>语气跟着你走：音量和语速的测量、急不急的判断。</summary>
public class UrgencyTests
{
    private static float[] Tone(float level, double seconds) => Enumerable.Repeat(level, (int)(16000 * seconds)).ToArray();

    [Fact]
    public void Measure_IgnoresSilenceAroundSpeech()
    {
        float[] pcm = [.. Tone(0, 0.5), .. Tone(0.1f, 1.0), .. Tone(0, 0.5)];
        var s = UrgencyMeter.Measure(pcm, "左边二楼有人");
        Assert.Equal(-20, s.LevelDb, 0.5);
        Assert.Equal(1.0, s.Voiced, 0.05);
        Assert.Equal(6.0, s.Rate, 0.3);
    }

    [Fact]
    public void Urgent_IsMuchLouder_OrLouderAndFaster()
    {
        var m = new UrgencyMeter();
        var shout = new SpeechEnergy(-20, 1.0, 5);
        Assert.False(m.IsUrgent(shout)); // 还不知道平时多响
        for (int i = 0; i < 6; i++) m.Learn(new SpeechEnergy(-30, 1.0, 5));
        Assert.True(m.IsUrgent(shout));
        Assert.False(m.IsUrgent(new SpeechEnergy(-26, 1.0, 5)));  // 响一点、语速正常
        Assert.True(m.IsUrgent(new SpeechEnergy(-26, 1.0, 8)));   // 响一点、还说得快
        Assert.False(m.IsUrgent(new SpeechEnergy(-30, 1.0, 10))); // 只是说得快
        Assert.False(m.IsUrgent(new SpeechEnergy(-10, 0.1, 1)));  // 一下杂音
    }

    [Fact]
    public void Urgent_Voice_OnlyChangesRateAndVolume()
    {
        var v = new TtsVoice("cosyvoice-x", "v", 1.05, null, null);
        var u = UrgencyMeter.Urgent(v);
        Assert.Equal(v with { Rate = 1.05 * UrgencyMeter.UrgentRate, Volume = UrgencyMeter.UrgentVolume }, u);
        var q = new TtsVoice("qwen3-tts-flash-realtime", "v", 1.0, null, null);
        Assert.Equal(q, UrgencyMeter.Urgent(q));
    }
}