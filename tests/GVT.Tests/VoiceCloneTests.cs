using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Quality;

namespace GVT.Tests;

/// <summary>1.0.5 声音复刻：录音检查、上传格式、接口解析、复刻音色合成英文。</summary>
public class VoiceCloneTests
{
    private const int Rate = 16000;

    /// <summary>“说话”用 0.6 秒一段的调幅音模拟，段与段之间停 gap 秒；底噪 noise。</summary>
    private static float[] Speech(double seconds, double gap = 0.3, float amp = 0.2f, float noise = 0.002f)
    {
        var rnd = new Random(1);
        var list = new List<float>();
        list.AddRange(Enumerable.Range(0, Rate / 2).Select(_ => noise * (float)(rnd.NextDouble() * 2 - 1)));
        double spoken = 0;
        while (spoken < seconds)
        {
            for (int i = 0; i < Rate * 0.6; i++) list.Add(amp * (float)Math.Sin(2 * Math.PI * 180 * i / Rate) + noise * (float)(rnd.NextDouble() * 2 - 1));
            spoken += 0.6;
            for (int i = 0; i < Rate * gap; i++) list.Add(noise * (float)(rnd.NextDouble() * 2 - 1));
        }
        return list.ToArray();
    }

    [Fact]
    public void Analyze_GoodSample_Passes()
    {
        var r = VoiceSample.Analyze(Speech(14), Rate);
        Assert.True(r.Ok, string.Join("；", r.Problems));
        Assert.InRange(r.SpeechSeconds, 13, 15.5);
        Assert.True(r.SnrDb > 30);
    }

    [Fact]
    public void Analyze_FindsTooShortLongPauseQuietAndClipped()
    {
        Assert.Contains(VoiceSample.Analyze(Speech(5), Rate).Problems, p => p.Contains("有效说话"));
        Assert.Contains(VoiceSample.Analyze(Speech(12, gap: 2.6), Rate).Problems, p => p.Contains("停顿"));
        Assert.Contains(VoiceSample.Analyze(Speech(12, amp: 0.01f, noise: 0.0005f), Rate).Problems, p => p.Contains("太小"));
        Assert.Contains(VoiceSample.Analyze(Speech(12, amp: 1.5f).Select(s => Math.Clamp(s, -1f, 1f)).ToArray(), Rate).Problems, p => p.Contains("破音"));
        Assert.Contains(VoiceSample.Analyze(Speech(12, amp: 0.05f, noise: 0.03f), Rate).Problems, p => p.Contains("噪声") || p.Contains("有效说话"));
    }

    [Fact]
    public void UploadWav_Is24kMono16bit_AndTrimsSilence()
    {
        var audio = new float[Rate * 3].Concat(Speech(11)).Concat(new float[Rate * 3]).ToArray();
        var wav = VoiceSample.ToUploadWav(audio, Rate);
        using var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(wav));
        Assert.Equal(24000, reader.WaveFormat.SampleRate);
        Assert.Equal(1, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.InRange(reader.TotalTime.TotalSeconds, 10, audio.Length / (double)Rate - 4); // 首尾静音裁掉了
        Assert.True(wav.Length < 10 * 1024 * 1024);
    }

    [Fact]
    public void Parse_ReadsVoiceIdStatusAndList()
    {
        var r = VoiceCustomization.Parse("""{"output":{"voice_id":"qwen-audio-vc-gvt-abc","status":"DEPLOYING"},"request_id":"x"}""");
        Assert.Equal(("qwen-audio-vc-gvt-abc", "DEPLOYING"), (r.VoiceId, r.Status));
        var list = VoiceCustomization.ParseList("""{"output":{"voice_list":[{"voice_id":"a","status":"OK"},{"voice_id":"b","status":"UNDEPLOYED"},{"x":1}]}}""");
        Assert.Equal(new[] { ("a", "OK"), ("b", "UNDEPLOYED") }, list);
        Assert.True(VoiceCustomization.LooksNotFound("音色定制失败 HTTP 400: {\"code\":\"InvalidParameter\",\"message\":\"voice not exist\"}"));
        Assert.False(VoiceCustomization.LooksNotFound("音色定制失败 HTTP 401: Unauthorized"));
    }

    [Fact]
    public void CloneVoice_SpeaksEnglishWithLanguageHint_DesignedVoiceDoesNot()
    {
        var cfg = new AppConfig();
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "qwen-audio-vc-me", Name = "我的声音", Kind = "clone", Language = "en", SampleLanguage = "zh" });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "qwen-audio-vd-x", Name = "自定义 1", Language = "en" });
        VoiceCatalog.LoadCustom(cfg);
        try
        {
            var clone = VoiceCatalog.Resolve("qwen-audio-vc-me", 1.0, VoiceStyle.Casual, "", VoiceCatalog.QwenAudio, "en");
            Assert.Equal("en", clone.LanguageHint);
            Assert.NotNull(clone.Instruction); // 复刻音色也支持开黑口语之类的风格
            Assert.True(VoiceCatalog.Find("qwen-audio-vc-me")!.IsClone);
            Assert.Null(VoiceCatalog.Resolve("qwen-audio-vd-x", 1.0, VoiceStyle.Casual, "", VoiceCatalog.QwenAudio, "en").LanguageHint);
        }
        finally { VoiceCatalog.LoadCustom(new AppConfig()); }
    }

    [Theory]
    [InlineData("Two on the left, second floor.", "two on the left second floor", 0)]
    [InlineData("Two on the left, second floor.", "two on the right second floor", 1.0 / 6)]
    [InlineData("I'm down.", "I'm down, man.", 0.5)]
    [InlineData("Nice shot.", "", 1)]
    public void WordErrorRate_Works(string reference, string heard, double expected)
        => Assert.Equal(expected, Regression.WordErrorRate(reference, heard), 3);
}
