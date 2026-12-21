using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>说话过程中显示的文字：另开一路识别专门用来显示，翻译仍用主识别。</summary>
public class PreviewTests
{
    private sealed class FakeAsr : IAsrSession
    {
        public event Action<string>? Partial;
        public string Final = "";
        public bool Finished, Aborted;
        public int Pushes;
        public double AudioSeconds => 1;
        public void Emit(string text) => Partial?.Invoke(text);
        public void Push(ReadOnlySpan<float> s) => Interlocked.Increment(ref Pushes);
        public Task<string> FinishAsync(CancellationToken ct) { Finished = true; return Task.FromResult(Final); }
        public void Abort() => Aborted = true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Translator : ITranslator
    {
        public readonly List<string> Seen = new();
        public Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            lock (Seen) Seen.Add(text);
            return Task.FromResult(new TranslationResult("T:" + text, 1, 1));
        }
    }

    private sealed class Tts : ITtsSession
    {
        public int SampleRate => 16000;
        public Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct) { onAudio(new float[160]); return Task.FromResult(text.Length); }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Services : ISpeechServices
    {
        public readonly FakeAsr Main = new(), Preview = new();
        public readonly Translator T = new();
        public readonly List<AsrRequest> Requests = new();
        public ITranslator Translator => T;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) { lock (Requests) Requests.Add(r); return r.Model == "preview" ? Preview : Main; }
        public ITtsSession PrepareTts(TtsVoice v) => new Tts();
    }

    private static (TranslationChannel ch, Services svc, List<SubtitleEvent> subs) Make(string? preview = "preview", int stallMs = 3000)
    {
        var svc = new Services();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions
        {
            Name = "发送", Direction = Direction.ZhToEn, PreviewAsrModel = preview, PreviewStallMs = stallMs,
            PreviewHotwords = new Dictionary<string, int> { ["撤离"] = 4 },
        }, svc, player, new UsageMeter(new BudgetConfig()));
        var subs = new List<SubtitleEvent>();
        ch.Subtitle += e => { lock (subs) subs.Add(e); };
        return (ch, svc, subs);
    }

    private static List<SubtitleEvent> Partials(List<SubtitleEvent> subs) { lock (subs) return subs.Where(s => s.Kind == SubtitleKind.Partial).ToList(); }

    [Fact]
    public void ShowsPreview_NotMainPartials_AndSplitsConfirmedFromTail()
    {
        var (ch, svc, subs) = Make();
        ch.BeginUtterance(new float[160]);
        ch.PushAudio(new float[160]);
        Assert.True(svc.Preview.Pushes >= 2); // 预录音 + 正在说的都送给了显示用识别
        Assert.Equal(new Dictionary<string, int> { ["撤离"] = 4 }, svc.Requests.Single(r => r.Model == "preview").Hotwords);

        svc.Main.Emit("后开");                // 主识别的中间结果（不准）不显示
        Assert.Empty(Partials(subs));

        svc.Preview.Emit("OK我要");           // 第一次：全部都是没确认的
        var p = Partials(subs).Last();
        Assert.Equal(("", "OK我要"), (p.Text, p.Tail));

        svc.Preview.Emit("OK，我要睡觉");      // 和上一次一致的“OK，我要”确认，后面的仍是尾巴
        p = Partials(subs).Last();
        Assert.Equal(("OK，我要", "睡觉"), (p.Text, p.Tail));
        Assert.DoesNotContain(Partials(subs), s => s.Text.Contains("后开") || s.Tail.Contains("后开"));
    }

    [Fact]
    public async Task TranslationUsesMainResult_AndPreviewIsClosedAtEnd()
    {
        var (ch, svc, subs) = Make();
        svc.Main.Final = "OK，我要睡觉去喽。";
        ch.BeginUtterance(new float[160]);
        svc.Preview.Emit("OK我要睡觉去了");
        ch.EndUtterance();
        svc.Preview.Emit("迟到的结果");          // 松键后才到的显示结果不再更新卡片
        Assert.DoesNotContain(Partials(subs), s => s.Tail.Contains("迟到") || s.Text.Contains("迟到"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && (!svc.Preview.Finished || svc.T.Seen.Count == 0)) await Task.Delay(5);
        Assert.True(svc.Preview.Finished);
        Assert.Equal("OK，我要睡觉去喽。", Assert.Single(svc.T.Seen));
    }

    [Fact]
    public void Cancel_AbortsPreview()
    {
        var (ch, svc, _) = Make();
        ch.BeginUtterance(new float[160]);
        ch.Cancel("取消本句");
        Assert.True(svc.Preview.Aborted);
    }

    [Fact]
    public async Task PreviewThatNeverAnswers_FallsBackToMainPartials()
    {
        var (ch, svc, subs) = Make(stallMs: 50);
        ch.BeginUtterance(new float[160]);
        svc.Main.Emit("左边");
        Assert.Empty(Partials(subs));
        await Task.Delay(120);
        svc.Main.Emit("左边二楼");
        Assert.Equal("左边二楼", Partials(subs).Last().Text);
        svc.Preview.Emit("迟到的");             // 已经判定坏了：这句之后都不再用它
        Assert.Equal("左边二楼", Partials(subs).Last().Text);
    }

    [Fact]
    public void SilentHoldBeforeSpeaking_DoesNotCountAsStall()
    {
        // 按住键先不说话：主识别没出结果时不算显示用识别落后
        var (ch, svc, subs) = Make(stallMs: 50);
        ch.BeginUtterance(new float[160]);
        Thread.Sleep(120);
        svc.Main.Emit("左边");
        svc.Preview.Emit("左边");
        Assert.Equal(("", "左边"), (Partials(subs).Last().Text, Partials(subs).Last().Tail));
    }

    [Fact]
    public void NoPreviewModel_ShowsMainPartials()
    {
        var (ch, svc, subs) = Make(preview: "");
        ch.BeginUtterance(new float[160]);
        svc.Main.Emit("左边二楼");
        Assert.Equal("左边二楼", Partials(subs).Single().Text);
        Assert.Single(svc.Requests);
    }

    [Theory]
    [InlineData("OK，我要睡觉", "Ok我要", "OK，我要")]
    [InlineData("给了我一个问卷，说你觉得上衣", "给了我一个问卷说你觉得啥", "给了我一个问卷，说你觉得")]
    [InlineData("好球", "", "")]
    [InlineData("左边。", "左边", "左边。")]
    [InlineData("后开", "OK", "")]
    public void AgreedPrefix(string a, string b, string expected) => Assert.Equal(expected, TranslationChannel.AgreedPrefix(a, b));

    [Theory]
    [InlineData("左边二楼有人。别冲过去", "左边二楼有人。别冲", "左边二楼有人。", "别冲", "过去")]
    [InlineData("左边二楼有人，别冲过去", "左边二楼有", "左边二楼有人。", "", "别冲过去")]   // 确认的部分还没超过已发出去的分句
    [InlineData("OK我要睡觉", "", "", "", "OK我要睡觉")]
    public void SplitShown(string text, string agreed, string spoken, string stable, string tail)
        => Assert.Equal((stable, tail), TranslationChannel.SplitShown(text, agreed, spoken));
}
