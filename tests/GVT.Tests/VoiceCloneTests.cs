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

    /// <summary>48 kHz 降到 24 kHz：15 kHz 的成分要滤掉（线性插值会把它折成 9 kHz 的杂音），1 kHz 的人声频段要原样保留。</summary>
    [Fact]
    public void UploadResample_RemovesAliasing()
    {
        static float[] Tone(double hz, int n) => Enumerable.Range(0, n).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / 48000))).ToArray();
        static double Rms(float[] x) => Math.Sqrt(x.Skip(2400).Take(x.Length - 4800).Average(v => (double)v * v));

        var high = VoiceSample.HighQualityResample(Tone(15000, 48000), 48000, 24000);
        var low = VoiceSample.HighQualityResample(Tone(1000, 48000), 48000, 24000);
        Assert.InRange(high.Length, 23900, 24100);
        Assert.True(Rms(high) < 0.01, $"15 kHz 残留 {Rms(high):F4}");
        Assert.InRange(Rms(low), 0.33, 0.38); // 0.5 的正弦 RMS ≈ 0.354

        var linear = new LinearResampler(48000, 24000, 1).Process(Tone(15000, 48000));
        Assert.True(Rms(linear) > 0.1); // 对照：旧做法确实会折回来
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

    /// <summary>
    /// “我的声音”不带风格指令、也不传 language_hints：实测开黑口语指令让英文和本人的声纹相似度明显下降，
    /// 不传语种提示英文照样读得准（docs/research/voice-clone.md 第 10 节）。设计音色照旧带风格。
    /// </summary>
    [Fact]
    public void CloneVoice_NoStyleInstructionOrLanguageHint_DesignedVoiceKeepsStyle()
    {
        var cfg = new AppConfig();
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "qwen-audio-vc-me", Model = "qwen-audio-3.1-tts-plus", Name = "我的声音", Kind = "clone", Language = "en", SampleLanguage = "zh" });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "qwen-audio-vd-x", Name = "自定义 1", Language = "en" });
        VoiceCatalog.LoadCustom(cfg);
        try
        {
            var clone = VoiceCatalog.Resolve("qwen-audio-vc-me", 1.2, VoiceStyle.Casual, "自定义指令", VoiceCatalog.QwenAudio, "en");
            Assert.Null(clone.LanguageHint);
            Assert.Null(clone.Instruction);
            Assert.Equal("qwen-audio-3.1-tts-plus", clone.Model); // 用音色绑定的模型，不是默认合成模型
            Assert.Equal(1.2, clone.Rate);
            Assert.True(VoiceCatalog.Find("qwen-audio-vc-me")!.IsClone);
            var designed = VoiceCatalog.Resolve("qwen-audio-vd-x", 1.0, VoiceStyle.Casual, "", VoiceCatalog.QwenAudio, "en");
            Assert.Null(designed.LanguageHint);
            Assert.NotNull(designed.Instruction);
        }
        finally { VoiceCatalog.LoadCustom(new AppConfig()); }
    }

    /// <summary>经典版、高保真版、母语发音版是同一项的三个版本；母语发音版 = 高保真版的音色加发音指令。</summary>
    [Fact]
    public void CloneVersions_NamesAndNativeInstruction()
    {
        var cfg = new AppConfig();
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vc-new", Model = "qwen-audio-3.1-tts-plus", Kind = "clone", Language = "en", SampleVersion = 2 });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vd-x", Name = "自定义 1", Language = "en" });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vc-old", Model = "qwen-audio-3.1-tts-flash", Kind = "clone", Language = "en" });
        VoiceCatalog.LoadCustom(cfg);
        try
        {
            string native = "vc-new" + VoiceCatalog.NativeSuffix;
            Assert.Equal(new[] { "vc-new", native, "vc-old", "vd-x" }, VoiceCatalog.Custom.Select(v => v.Id));
            Assert.Equal(new[] { "高保真版", "母语发音版", "经典版" }, VoiceCatalog.Custom.Where(v => v.IsClone).Select(v => v.Version));
            Assert.Equal("个人音色 · 母语发音版", VoiceCatalog.Find(native)!.Name); // 控制台显示的名字

            var voice = VoiceCatalog.Resolve(native, 1.0, VoiceStyle.Casual, "自定义指令", VoiceCatalog.QwenAudio, "en");
            Assert.Equal("vc-new", voice.Voice); // 发给平台的是真实音色 ID
            Assert.Equal("qwen-audio-3.1-tts-plus", voice.Model);
            Assert.Equal(VoiceCatalog.NativeAccentInstruction, voice.Instruction);
            Assert.Null(VoiceCatalog.Resolve("vc-new", 1.0, VoiceStyle.Casual, "", VoiceCatalog.QwenAudio, "en").Instruction);
            Assert.Null(VoiceCatalog.Resolve("vc-old", 1.0, VoiceStyle.Casual, "", VoiceCatalog.QwenAudio, "en").Instruction);
        }
        finally { VoiceCatalog.LoadCustom(new AppConfig()); }
    }

    /// <summary>声音列表里个人音色只占一张卡片：正在用哪版就是哪版，换成别的声音后还是上次那版。</summary>
    [Fact]
    public void EnglishCards_OnePersonalVoiceCard_RemembersVersion()
    {
        var cfg = new AppConfig();
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vc-new", Model = "qwen-audio-3.1-tts-plus", Kind = "clone", Language = "en", SampleVersion = 2 });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vc-old", Model = "qwen-audio-3.1-tts-flash", Kind = "clone", Language = "en" });
        cfg.CustomVoices.Add(new CustomVoiceConfig { Id = "vd-x", Name = "自定义 1", Language = "en" });
        VoiceCatalog.LoadCustom(cfg);
        try
        {
            VoiceInfo Card() => Assert.Single(VoiceCatalog.EnglishCards(cfg.Send), v => v.IsClone);

            Assert.Equal(("vc-new", "个人音色", "高保真版"), (Card().Id, Card().Name, Card().Description)); // 没记过：高保真版
            Assert.Contains(VoiceCatalog.EnglishCards(cfg.Send), v => v.Id == "vd-x");

            cfg.Send.Voice = "vc-new" + VoiceCatalog.NativeSuffix;
            Assert.Equal((cfg.Send.Voice, "母语发音版"), (Card().Id, Card().Description));

            cfg.Send.CloneVoice = "vc-old";
            cfg.Send.Voice = "Ryan";
            Assert.Equal("vc-old", Card().Id); // 记着经典版就还是经典版

            // 记住的版本不在了（删掉或重录）：退回现有的第一个
            cfg.CustomVoices.RemoveAll(v => v.Id == "vc-old");
            VoiceCatalog.LoadCustom(cfg);
            Assert.Equal("vc-new", Card().Id);

            cfg.CustomVoices.RemoveAll(v => v.IsClone);
            VoiceCatalog.LoadCustom(cfg);
            Assert.DoesNotContain(VoiceCatalog.EnglishCards(cfg.Send), v => v.IsClone);
        }
        finally { VoiceCatalog.LoadCustom(new AppConfig()); }
    }

    /// <summary>分段录音：每段开头看提示句的那几秒静音，不算“停顿太久”，接起来后也裁掉。</summary>
    [Fact]
    public void Segments_JoinTrimsSilence_AndDoesNotCountItAsPause()
    {
        float[] Card(double seconds) => new float[Rate * 4].Concat(Speech(seconds)).Concat(new float[Rate * 3]).ToArray();
        var cards = new[] { Card(5), Card(5), Card(5) };
        var r = VoiceSample.AnalyzeSegments(cards, Rate);
        Assert.True(r.Ok, string.Join("；", r.Problems));
        Assert.InRange(r.LongestPauseSeconds, 0, VoiceSample.MaxPauseSeconds);
        // 三段各约 8.5 秒：原始录音里每段前后的 7 秒静音都裁掉了
        Assert.InRange(VoiceSample.Join(cards, Rate).Length / (double)Rate, 23, 28);
        Assert.Contains(VoiceSample.AnalyzeSegments(new[] { Card(5) }, Rate).Problems, p => p.Contains("有效说话"));
    }

    [Fact]
    public void SegmentProblem_FindsSilentAndClippedParts()
    {
        Assert.Null(VoiceSample.SegmentProblem(Speech(4), Rate));
        Assert.NotNull(VoiceSample.SegmentProblem(new float[Rate * 3], Rate));
        Assert.Contains("破音", VoiceSample.SegmentProblem(Speech(4, amp: 1.5f).Select(s => Math.Clamp(s, -1f, 1f)).ToArray(), Rate));
    }

    /// <summary>上传前把音量调到统一水平（合成音量跟着样本走），但不削波。</summary>
    [Fact]
    public void NormalizeLevel_BoostsQuietSample_WithoutClipping()
    {
        var quiet = Speech(6, amp: 0.03f, noise: 0.0002f);
        var loud = VoiceSample.NormalizeLevel(quiet, Rate);
        Assert.InRange(VoiceSample.Analyze(loud, Rate).SpeechDb, -22, -18);
        Assert.True(loud.Max(Math.Abs) <= 0.971f);
        var spiky = quiet.ToArray();
        spiky[100] = 0.9f;
        Assert.True(VoiceSample.NormalizeLevel(spiky, Rate).Max(Math.Abs) <= 0.971f);
    }

    [Theory]
    [InlineData("Two on the left, second floor.", "two on the left second floor", 0)]
    [InlineData("Two on the left, second floor.", "two on the right second floor", 1.0 / 6)]
    [InlineData("I'm down.", "I'm down, man.", 0.5)]
    [InlineData("Nice shot.", "", 1)]
    public void WordErrorRate_Works(string reference, string heard, double expected)
        => Assert.Equal(expected, Regression.WordErrorRate(reference, heard), 3);
}
