using GVT.App.Models;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>边听边出译文：队友长句还没说完时，浮窗先出草稿，稳定部分固定下来。</summary>
public class DraftTests
{
    private sealed class FakeAsr : IAsrSession
    {
        public event Action<string>? Partial;
        public string Final = "";
        public double AudioSeconds => 3;
        public void Emit(string text) => Partial?.Invoke(text);
        public void Push(ReadOnlySpan<float> s) { }
        public Task<string> FinishAsync(CancellationToken ct) => Task.FromResult(Final);
        public void Abort() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Translator : ITranslator
    {
        public readonly List<(string Text, string Earlier)> Drafts = new();
        public Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
            => Task.FromResult(new TranslationResult("终:" + text, 1, 1));
        public Task<TranslationResult> DraftAsync(string partial, Direction d, IReadOnlyList<string> ctx, string earlier, CancellationToken ct)
        {
            lock (Drafts) Drafts.Add((partial, earlier));
            return Task.FromResult(new TranslationResult("草:" + partial, 1, 1));
        }
        public int Count { get { lock (Drafts) return Drafts.Count; } }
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
        public readonly FakeAsr Asr = new();
        public readonly Translator T = new();
        public ITranslator Translator => T;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) => Asr;
        public ITtsSession PrepareTts(TtsVoice v) => new Tts();
    }

    private static (TranslationChannel ch, Services svc, List<SubtitleEvent> subs) Make(bool drafts = true, int afterMs = 0, bool speculate = false)
    {
        var svc = new Services();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions
        {
            Name = "接收", Direction = Direction.EnToZh, Incoming = true,
            Drafts = drafts, DraftAfterMs = afterMs, DraftIntervalMs = 40, DraftPollMs = 5, Speculate = speculate, FilterBackchannel = true,
        }, svc, player, new UsageMeter(new BudgetConfig()));
        var subs = new List<SubtitleEvent>();
        ch.Subtitle += e => { lock (subs) subs.Add(e); };
        return (ch, svc, subs);
    }

    private static List<SubtitleEvent> Of(List<SubtitleEvent> subs, SubtitleKind kind) { lock (subs) return subs.Where(s => s.Kind == kind).ToList(); }

    private static async Task Until(Func<bool> done)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && sw.ElapsedMilliseconds < 3000) await Task.Delay(5);
        Assert.True(done());
    }

    [Fact]
    public async Task FinishedClauseIsFrozen_OnlyTheTailIsRetranslated()
    {
        var (ch, svc, subs) = Make();
        ch.BeginUtterance(new float[160]);
        svc.Asr.Emit("Two on the left side. they are");
        await Until(() => Of(subs, SubtitleKind.Draft).Count == 1);
        var first = Of(subs, SubtitleKind.Draft)[0];
        Assert.Equal(("草:Two on the left side.", "草:they are"), (first.Text, first.Tail));

        await Task.Delay(80);
        Assert.Equal(2, svc.T.Count); // 没有新字就不再请求

        svc.Asr.Emit("Two on the left side. they are pushing us now");
        await Until(() => Of(subs, SubtitleKind.Draft).Count == 2);
        var second = Of(subs, SubtitleKind.Draft)[1];
        Assert.StartsWith(first.Text, second.Text);
        Assert.Equal(("they are pushing us now", "草:Two on the left side."), svc.T.Drafts.Last()); // 带上屏幕上已有的前文
        // 尾部两次译文一致的开头转为稳定
        Assert.EndsWith("草:they are", second.Text);
        Assert.Equal(" pushing us now", second.Tail);
        ch.Cancel("结束");
    }

    [Fact]
    public async Task FinalTranslationReplacesDraft_AndNoMoreDraftsAfterwards()
    {
        var (ch, svc, subs) = Make();
        svc.Asr.Final = "They are pushing us now";
        ch.BeginUtterance(new float[160]);
        svc.Asr.Emit("They are pushing us");
        await Until(() => Of(subs, SubtitleKind.Draft).Count == 1);
        ch.EndUtterance();
        await Until(() => Of(subs, SubtitleKind.Translation).Count == 1);
        Assert.Equal("终:They are pushing us now", Of(subs, SubtitleKind.Translation)[0].Text);
        var count = svc.T.Count;
        svc.Asr.Emit("They are pushing us now and more words");
        await Task.Delay(80);
        Assert.Equal(count, svc.T.Count);
    }

    [Theory]
    [InlineData(false, 0, "They are pushing us now")]     // 开关关了
    [InlineData(true, 60_000, "They are pushing us now")]  // 话还不够长
    [InlineData(true, 0, "左边二楼有两个人在架枪")]          // 队友说的本来就是中文
    [InlineData(true, 0, "they are")]                      // 字太少
    [InlineData(true, 0, "Yeah, okay, yeah.")]             // 语气词
    public async Task NoDraft(bool enabled, int afterMs, string partial)
    {
        var (ch, svc, subs) = Make(enabled, afterMs);
        ch.BeginUtterance(new float[160]);
        svc.Asr.Emit(partial);
        await Task.Delay(100);
        Assert.Equal(0, svc.T.Count);
        Assert.Empty(Of(subs, SubtitleKind.Draft));
        ch.Cancel("结束");
    }

    [Fact]
    public async Task Pause_DraftsShortSentenceWithoutWaiting()
    {
        var (ch, svc, subs) = Make(afterMs: 60_000);
        ch.BeginUtterance(new float[160]);
        svc.Asr.Emit("They are pushing us");
        await Task.Delay(60);
        Assert.Equal(0, svc.T.Count); // 话还短、也没停顿
        ch.SpeechPaused(200);
        await Until(() => Of(subs, SubtitleKind.Draft).Count == 1);
        Assert.Equal("草:They are pushing us", Of(subs, SubtitleKind.Draft)[0].Tail);
        ch.Cancel("结束");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)] // 草稿开关关了：停顿时照样先翻，但不显示
    public async Task Pause_ShowsTheEarlyTranslation_AndFastDraftDoesNotReplaceIt(bool drafts, bool shown)
    {
        var (ch, svc, subs) = Make(drafts, afterMs: 60_000, speculate: true);
        ch.BeginUtterance(new float[160]);
        svc.Asr.Emit("They are pushing us now");
        ch.SpeechPaused(200);
        await Task.Delay(150);
        var last = Of(subs, SubtitleKind.Draft).LastOrDefault();
        Assert.Equal(shown, last != null);
        if (last != null) Assert.Equal("终:They are pushing us now", last.Text + last.Tail);
        ch.Cancel("结束");
    }

    [Theory]
    [InlineData("Two on the left side. they are", "Two on the left side.", "they are")]
    [InlineData("Two on the left side.", "", "Two on the left side.")]           // 句号后面还没接着话：还可能变
    [InlineData("Okay, they are pushing", "", "Okay, they are pushing")]        // 分句太短
    [InlineData("He has 3.5 seconds left on it", "", "He has 3.5 seconds left on it")]
    public void SplitsClause(string text, string clause, string tail)
        => Assert.Equal((clause, tail), TranslationChannel.SplitClause(text, "en"));

    [Fact]
    public void CardShowsDraftUntilTheRealTranslationArrives()
    {
        var store = new TimelineStore();
        store.Apply(new SubtitleEvent("接收", 7, SubtitleKind.Draft, "迟到的", DateTime.Now) { Tail = "" });
        Assert.Empty(store.Items); // 草稿不会单独造出一张卡片

        store.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Partial, "they are", DateTime.Now) { Tail = " pushing" });
        store.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Draft, "他们在", DateTime.Now) { Tail = "推进" });
        var item = Assert.Single(store.Items);
        Assert.Equal(("他们在", "推进", "they are pushing"), (item.Primary, item.PendingTail, item.Secondary));

        store.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Source, "They are pushing us.", DateTime.Now) { Tail = "" });
        Assert.Equal(("他们在", "推进", "They are pushing us."), (item.Primary, item.PendingTail, item.Secondary));
        store.Apply(new SubtitleEvent("接收", 1, SubtitleKind.Translation, "他们推过来了。", DateTime.Now) { Tail = "" });
        Assert.Equal(("他们推过来了。", "", "They are pushing us."), (item.Primary, item.PendingTail, item.Secondary));
    }
}
