using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>译音带情绪：标签只加在送去合成的文字上，浮窗和记录仍是原译文。</summary>
public class EmotionTests
{
    private sealed class FakeAsr(string final) : IAsrSession
    {
        public event Action<string>? Partial { add { } remove { } }
        public double AudioSeconds => 1;
        public void Push(ReadOnlySpan<float> s) { }
        public Task<string> FinishAsync(CancellationToken ct) => Task.FromResult(final);
        public void Abort() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Translator(string emotion) : ITranslator
    {
        public int Plain, Toned;
        public Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref Plain);
            return Task.FromResult(new TranslationResult("Get out of my way!", 1, 1));
        }
        public Task<TranslationResult> TranslateWithToneAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref Toned);
            return Task.FromResult(new TranslationResult("Get out of my way!", 1, 1) { Emotion = emotion });
        }
    }

    private sealed class Tts(List<string> said) : ITtsSession
    {
        public int SampleRate => 16000;
        public Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct)
        {
            lock (said) said.Add(text);
            onAudio(new float[160]);
            return Task.FromResult(text.Length);
        }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Services(string emotion) : ISpeechServices
    {
        public readonly Translator T = new(emotion);
        public readonly List<string> Said = new();
        public ITranslator Translator => T;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) => new FakeAsr("给我让开！");
        public ITtsSession PrepareTts(TtsVoice v) => new Tts(Said);
    }

    private static async Task<(string Said, string Shown, Translator T)> Send(bool enabled, string emotion, string model = "qwen-audio-3.1-tts-flash")
    {
        var svc = new Services(emotion);
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions
        {
            Name = "发送", Direction = Direction.ZhToEn, Emotion = enabled,
            Tts = new TtsVoice(model, "v", 1.0, "en", ""),
        }, svc, player, new UsageMeter(new BudgetConfig()));
        var shown = "";
        ch.Subtitle += e => { if (e.Kind == SubtitleKind.Translation) shown = e.Text; };
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 3000) { lock (svc.Said) if (svc.Said.Count > 0) break; await Task.Delay(5); }
        lock (svc.Said) return (Assert.Single(svc.Said), shown, svc.T);
    }

    [Fact]
    public async Task TagGoesToSynthesisOnly()
    {
        var (said, shown, t) = await Send(true, "angry");
        Assert.Equal("[angry]Get out of my way!", said);
        Assert.Equal("Get out of my way!", shown);
        Assert.Equal((0, 1), (t.Plain, t.Toned));
    }

    [Fact]
    public async Task Off_NothingAddedAndNotAskedFor()
    {
        var (said, _, t) = await Send(false, "angry");
        Assert.Equal("Get out of my way!", said);
        Assert.Equal((1, 0), (t.Plain, t.Toned));
    }

    [Theory]
    [InlineData("", "qwen-audio-3.1-tts-flash")]        // 平静
    [InlineData("angry", "qwen3-tts-flash-realtime")]   // 不认标签的音色
    [InlineData("angry", "cosyvoice-v3-flash")]
    public async Task NoTag(string emotion, string model)
        => Assert.Equal("Get out of my way!", (await Send(true, emotion, model)).Said);

    [Theory]
    [InlineData("", true, "[shouting]")]       // 文字看不出、喊得急：按喊叫
    [InlineData("sad", true, "[sad]")]         // 文字看得出时以文字为准
    [InlineData("", false, "")]
    public void TagFromWordsAndLoudness(string emotion, bool urgent, string tag)
        => Assert.Equal(tag, TranslationChannel.EmotionTag("qwen-audio-3.1-tts-plus", emotion, urgent));

    [Theory]
    [InlineData("{\"t\":\"Go!\",\"c\":\"high\",\"e\":\"Excited\"}", "excited")]
    [InlineData("{\"t\":\"Go!\",\"c\":\"high\",\"e\":\"neutral\"}", "")]
    [InlineData("{\"t\":\"Go!\",\"c\":\"high\",\"e\":\"furious\"}", "")]
    [InlineData("{\"t\":\"Go!\",\"c\":\"high\"}", "")]
    public void ParsesEmotion(string reply, string emotion) => Assert.Equal(emotion, QwenTranslator.ParseEmotion(reply));
}
