using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using GVT.Core.Speakers;

namespace GVT.Tests;

public class SpeakerTests
{
    private static float[] Sine(double hz, double seconds, float amp = 0.3f)
        => Enumerable.Range(0, (int)(16000 * seconds)).Select(i => amp * (float)Math.Sin(2 * Math.PI * hz * i / 16000)).ToArray();

    private static float[] Noise(int seed, double seconds, float amp = 0.2f)
    {
        var r = new Random(seed);
        return Enumerable.Range(0, (int)(16000 * seconds)).Select(_ => amp * (float)(r.NextDouble() * 2 - 1)).ToArray();
    }

    // ---------- Fbank ----------

    [Theory]
    [InlineData(399, 0)]
    [InlineData(400, 1)]
    [InlineData(16000, 98)]   // Kaldi snip_edges：1 + (16000 - 400) / 160
    public void Fbank_FrameCount(int samples, int frames) => Assert.Equal(frames, Fbank.FrameCount(samples));

    [Fact]
    public void Fft_MatchesNaiveDft()
    {
        var r = new Random(1);
        var x = Enumerable.Range(0, 16).Select(_ => r.NextDouble()).ToArray();
        var re = x.ToArray(); var im = new double[16];
        Fbank.Fft(re, im);
        for (int k = 0; k < 16; k++)
        {
            double sr = 0, si = 0;
            for (int n = 0; n < 16; n++) { sr += x[n] * Math.Cos(2 * Math.PI * k * n / 16); si -= x[n] * Math.Sin(2 * Math.PI * k * n / 16); }
            Assert.Equal(sr, re[k], 9);
            Assert.Equal(si, im[k], 9);
        }
    }

    [Fact]
    public void Fbank_SineEnergyLandsInTheRightMelBin()
    {
        var fb = new Fbank();
        var feats = fb.Compute(Sine(1000, 0.5), out int frames, subtractMean: false);
        // 1000 Hz 在梅尔刻度上的位置 → 应该是能量最大的那个滤波器
        double melLow = Fbank.Mel(20), melHigh = Fbank.Mel(8000), delta = (melHigh - melLow) / 81;
        int expected = (int)Math.Round((Fbank.Mel(1000) - melLow) / delta) - 1;
        var mid = feats.Skip(frames / 2 * 80).Take(80).ToArray();
        int peak = Array.IndexOf(mid, mid.Max());
        Assert.InRange(peak, expected - 1, expected + 1);
    }

    [Fact]
    public void Fbank_WithMeanRemoval_IgnoresVolume()
    {
        var fb = new Fbank();
        var quiet = fb.Compute(Noise(3, 0.5, 0.05f), out _);
        var loud = fb.Compute(Noise(3, 0.5, 0.4f), out _);
        for (int i = 0; i < quiet.Length; i++) Assert.Equal(quiet[i], loud[i], 2);
    }

    // ---------- 聚类 ----------

    private static float[] Vec(params float[] v) => SpeakerEmbedder.Normalize(v);

    [Fact]
    public void Clusterer_GroupsSimilarAndSplitsDifferent()
    {
        var c = new SpeakerClusterer(0.8f);
        Assert.Equal("A", c.Assign(1, Vec(1, 0, 0)).Speaker);
        Assert.Equal("A", c.Assign(2, Vec(0.95f, 0.1f, 0)).Speaker);
        Assert.Equal("B", c.Assign(3, Vec(0, 1, 0)).Speaker);
        Assert.Equal("B", c.Assign(4, Vec(0.1f, 0.95f, 0)).Speaker);
        Assert.Equal(new[] { "A", "B" }, c.Speakers);
    }

    [Fact]
    public void Clusterer_ShortUtteranceDoesNotCreateSpeaker()
    {
        var c = new SpeakerClusterer(0.8f);
        c.Assign(1, Vec(1, 0, 0));
        Assert.Null(c.Assign(2, Vec(0, 1, 0), canCreate: false).Speaker);   // 和 A 不像、又太短：判断不了
        Assert.Equal("A", c.Assign(3, Vec(0.9f, 0.1f, 0), canCreate: false).Speaker); // 像 A：照样归给 A
        Assert.Single(c.Speakers);
    }

    [Fact]
    public void Clusterer_MaxSpeakers_ForcesNearest()
    {
        var c = new SpeakerClusterer(0.99f, maxSpeakers: 2);
        c.Assign(1, Vec(1, 0, 0));
        c.Assign(2, Vec(0, 1, 0));
        Assert.Equal("A", c.Assign(3, Vec(0.7f, 0.3f, 0.2f)).Speaker);
        Assert.Equal(2, c.Speakers.Count);
    }

    [Fact]
    public void Clusterer_ReassignAndMerge()
    {
        var c = new SpeakerClusterer(0.8f);
        c.Assign(1, Vec(1, 0, 0));
        c.Assign(2, Vec(0, 1, 0));
        c.Assign(3, Vec(0, 0.9f, 0.1f));
        // 第 3 句其实是 A 说的
        Assert.Equal("A", c.Reassign(3, "A"));
        Assert.Equal("A", c.SpeakerOf(3));
        // 新建一个队友
        Assert.Equal("C", c.Reassign(2, null));
        Assert.DoesNotContain("B", c.Speakers);  // B 没有句子了
        // 合并
        c.Merge("C", "A");
        Assert.Equal(new[] { "A" }, c.Speakers);
        Assert.Equal("A", c.SpeakerOf(2));
        Assert.Null(c.Reassign(99, "A"));
    }

    // ---------- 真实模型 ----------

    private static string ModelPath => Path.Combine(AudioTests.FindRepoRoot(), "models", "speaker_campplus_zh_en.onnx");

    [Fact]
    public void Embedder_ProducesStableUnitVectors()
    {
        if (!File.Exists(ModelPath)) return;
        using var e = new SpeakerEmbedder(ModelPath);
        Assert.Equal(192, e.Dimension);
        var a = Noise(5, 2);
        var v1 = e.Embed(a)!;
        var v2 = e.Embed(a)!;
        Assert.Equal(1.0, Math.Sqrt(v1.Sum(x => (double)x * x)), 3);
        Assert.Equal(1.0f, SpeakerEmbedder.Cosine(v1, v2), 3);
        Assert.Null(e.Embed(Noise(5, 0.3)));                         // 太短
        Assert.Null(e.Embed(new float[32000]));                      // 全是静音
    }

    [Fact]
    public void TrimSilence_RemovesLeadingAndTrailingQuiet()
    {
        var s = new float[16000].Concat(Sine(300, 1)).Concat(new float[16000]).ToArray();
        var t = SpeakerEmbedder.TrimSilence(s);
        Assert.InRange(t.Length, 16000, 16000 + 5 * 320);
    }

    // ---------- 接进翻译流程 ----------

    private sealed class Asr : IAsrSession
    {
        public event Action<string>? Partial;
        public double AudioSeconds => 2;
        public void Push(ReadOnlySpan<float> s) => Partial?.Invoke("...");
        public Task<string> FinishAsync(CancellationToken ct) => Task.FromResult("Two on the left, second floor.");
        public void Abort() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Tts : ITtsSession
    {
        public int SampleRate => 16000;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct) { await Task.Delay(5, ct); onAudio(new float[160].Select(_ => 0.2f).ToArray()); return 1; }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Svc : ISpeechServices
    {
        public readonly List<TtsVoice> Voices = new();
        public readonly List<IReadOnlyList<string>> Contexts = new();
        private sealed class Tr(Svc s) : ITranslator
        {
            public Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
            {
                lock (s.Contexts) s.Contexts.Add(ctx);
                return Task.FromResult(new TranslationResult("左边二楼两个。", 1, 1));
            }
        }
        public ITranslator Translator => new Tr(this);
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) => new Asr();
        public ITtsSession PrepareTts(TtsVoice v) { lock (Voices) Voices.Add(v); return new Tts(); }
    }

    [Fact]
    public async Task Channel_LabelsSpeaker_AndUsesTheirVoice()
    {
        if (!File.Exists(ModelPath)) return;
        using var tracker = new SpeakerTracker(ModelPath, 0.35f);
        var svc = new Svc();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var speakerVoice = new TtsVoice("m", "voice-for-A", 1, null, null);
        var ch = new TranslationChannel(new ChannelOptions
        {
            Name = "接收", Direction = Direction.EnToZh, Incoming = true, Speakers = tracker,
            VoiceForSpeaker = s => s == "A" ? speakerVoice : new TtsVoice("m", "default", 1, null, null),
        }, svc, player, new UsageMeter(new BudgetConfig()));
        var subs = new List<SubtitleEvent>();
        var done = new List<LatencyRecord>();
        ch.Subtitle += e => { lock (subs) subs.Add(e); };
        ch.Completed += r => { lock (done) done.Add(r); };

        ch.BeginUtterance(new float[160]);
        ch.PushAudio(Noise(9, 2.5));
        ch.EndUtterance();
        var buf = new float[160];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000) { player.Read(buf, 0, 160); lock (done) if (done.Count == 1) break; await Task.Delay(5); }

        Assert.Contains(subs, s => s.Kind == SubtitleKind.Speaker && s.Text == "A");
        Assert.Equal("voice-for-A", svc.Voices.Single().Voice);
        Assert.Equal("A", ch.SpeakerOf(done.Single().Id));
    }
}
