using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>双击按住说话键取消、发出前等一下。</summary>
public class CancelTests
{
    // ---------- 点一下 / 双击 ----------

    private static (PushToTalkTaps taps, Action<double> wait) Taps()
    {
        double now = 1000;
        return (new PushToTalkTaps { NowMs = () => now }, ms => now += ms);
    }

    [Fact]
    public void LongHold_IsSpeech()
    {
        var (t, wait) = Taps();
        t.Down(); wait(800);
        Assert.Equal(PushToTalkRelease.Speech, t.Up());
    }

    [Fact]
    public void SpeakThenQuickDoubleClick_IsDoubleTap()
    {
        var (t, wait) = Taps();
        t.Down(); wait(1500); Assert.Equal(PushToTalkRelease.Speech, t.Up());   // 说完松开
        wait(300);
        t.Down(); wait(90); Assert.Equal(PushToTalkRelease.Tap, t.Up());        // 第一下
        wait(150);
        t.Down(); wait(90); Assert.Equal(PushToTalkRelease.DoubleTap, t.Up());  // 第二下
        wait(150);
        t.Down(); wait(90); Assert.Equal(PushToTalkRelease.Tap, t.Up());        // 第三下不再算双击
    }

    [Fact]
    public void TwoSlowClicks_AreNotDoubleTap()
    {
        var (t, wait) = Taps();
        t.Down(); wait(90); Assert.Equal(PushToTalkRelease.Tap, t.Up());
        wait(900);
        t.Down(); wait(90); Assert.Equal(PushToTalkRelease.Tap, t.Up());
    }

    [Fact]
    public void ClickThenSpeak_IsSpeech()
    {
        var (t, wait) = Taps();
        t.Down(); wait(90); t.Up();
        wait(150);
        t.Down(); wait(1200);
        Assert.Equal(PushToTalkRelease.Speech, t.Up());
    }

    // ---------- 发出前等一下（播放队列） ----------

    [Fact]
    public void Player_WaitsBeforeStarting_ThenPlaysInOrder()
    {
        var t = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        var p = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true, Clock = () => t, HoldBeforeStartSeconds = 0.5 };
        var holding = new List<long>();
        var started = new List<long>();
        p.SlotHolding += s => holding.Add(s.Id);
        p.SlotStarted += s => started.Add(s.Id);
        var a = p.Enqueue(1, 0);
        var b = p.Enqueue(2, 0);
        p.Append(b, Enumerable.Repeat(0.2f, 160).ToArray()); // 后一句先合成好，也要排在后面
        p.Append(a, Enumerable.Repeat(0.1f, 160).ToArray());
        p.Complete(a); p.Complete(b);
        Assert.Equal(new long[] { 2, 1 }, holding);

        var buf = new float[160];
        t = t.AddMilliseconds(300);
        p.Read(buf, 0, buf.Length);
        Assert.All(buf, v => Assert.Equal(0f, v));             // 还在等
        Assert.Empty(started);

        t = t.AddMilliseconds(250);
        p.Read(buf, 0, buf.Length);
        Assert.Equal(0.1f, buf[0], 3);                           // 时间到，先播第一句
        Assert.Equal(new long[] { 1 }, started);
        p.Read(buf, 0, buf.Length);
        Assert.Equal(0.2f, buf[0], 3);                           // 第二句也等够了，接着播
    }

    [Fact]
    public void Player_CancelDuringWait_NothingIsPlayed()
    {
        var t = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        var p = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true, Clock = () => t, HoldBeforeStartSeconds = 0.5 };
        var a = p.Enqueue(1, 0);
        p.Append(a, Enumerable.Repeat(0.1f, 160).ToArray());
        p.Complete(a);
        t = t.AddMilliseconds(200);
        p.CancelBelowEpoch(1, "取消本句");
        t = t.AddMilliseconds(500);
        var buf = new float[320];
        p.Read(buf, 0, buf.Length);
        Assert.All(buf, v => Assert.Equal(0f, v));
        Assert.Equal(0, p.PendingCount);
    }

    [Fact]
    public void Player_NoWait_PlaysImmediately_AndNoHoldingEvent()
    {
        var p = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        int holding = 0;
        p.SlotHolding += _ => holding++;
        var a = p.Enqueue(1, 0);
        p.Append(a, Enumerable.Repeat(0.1f, 160).ToArray());
        var buf = new float[160];
        p.Read(buf, 0, buf.Length);
        Assert.Equal(0.1f, buf[0], 3);
        Assert.Equal(0, holding);
    }

    // ---------- 通道 ----------

    private sealed class Asr : IAsrSession
    {
        public event Action<string>? Partial;
        public string Final = "";
        public bool Aborted;
        public double AudioSeconds => 1;
        public void Emit(string t) => Partial?.Invoke(t);
        public void Push(ReadOnlySpan<float> s) { }
        public Task<string> FinishAsync(CancellationToken ct) => Task.FromResult(Final);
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
        public Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct) { onAudio(Enumerable.Repeat(0.3f, 160).ToArray()); return Task.FromResult(text.Length); }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Services : ISpeechServices
    {
        public readonly List<Asr> Sessions = new();
        public readonly Translator T = new();
        public string NextFinal = "";
        public ITranslator Translator => T;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) { var a = new Asr { Final = NextFinal }; lock (Sessions) Sessions.Add(a); return a; }
        public ITtsSession PrepareTts(TtsVoice v) => new Tts();
    }

    private static (TranslationChannel ch, Services svc, SpeechQueuePlayer player, List<SubtitleEvent> subs, List<LatencyRecord> done) Channel(int holdMs)
    {
        var svc = new Services();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions { Name = "发送", Direction = Direction.ZhToEn, HoldBeforeSendMs = holdMs }, svc, player, new UsageMeter(new BudgetConfig()));
        var subs = new List<SubtitleEvent>();
        var done = new List<LatencyRecord>();
        ch.Subtitle += e => { lock (subs) subs.Add(e); };
        ch.Completed += r => { lock (done) done.Add(r); };
        return (ch, svc, player, subs, done);
    }

    private static async Task WaitUntil(Func<bool> cond, int maxMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < maxMs) await Task.Delay(5);
    }

    [Fact]
    public async Task DiscardCurrent_DropsOnlyTheClick_NotTheSentenceBeingSent()
    {
        var (ch, svc, player, subs, _) = Channel(holdMs: 0);
        svc.NextFinal = "左边二楼有人。";
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();                       // 说完的那句照常处理
        svc.NextFinal = "嗯";
        ch.BeginUtterance(new float[160]);       // 点了一下
        ch.DiscardCurrent();
        Assert.True(svc.Sessions[1].Aborted);
        await WaitUntil(() => { lock (svc.T.Seen) return svc.T.Seen.Count > 0; });
        await Task.Delay(50);
        Assert.Equal("左边二楼有人。", Assert.Single(svc.T.Seen));
        Assert.True(ch.HasPending);
        Assert.False(ch.IsCapturing);
    }

    [Fact]
    public async Task Hold_MarksTranslationAsHolding_ThenPlaying()
    {
        var (ch, svc, player, subs, done) = Channel(holdMs: 100);
        svc.NextFinal = "左边二楼有人。";
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await WaitUntil(() => { lock (subs) return subs.Any(s => s.Kind == SubtitleKind.Holding); });
        lock (subs)
        {
            Assert.Equal(100, subs.Single(s => s.Kind == SubtitleKind.Translation).HoldMs);
            Assert.Equal(100, subs.Single(s => s.Kind == SubtitleKind.Holding).HoldMs);
        }
        var buf = new float[160];
        player.Read(buf, 0, buf.Length);
        Assert.All(buf, v => Assert.Equal(0f, v));                  // 还在等
        await Task.Delay(130);
        player.Read(buf, 0, buf.Length);
        Assert.Equal(0.3f, buf[0], 3);
        lock (subs) Assert.Contains(subs, s => s.Kind == SubtitleKind.Playing);
    }

    [Fact]
    public async Task CancelWhileHolding_NothingReachesTeammates()
    {
        var (ch, svc, player, subs, done) = Channel(holdMs: 500);
        svc.NextFinal = "左边二楼有人。";
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await WaitUntil(() => { lock (subs) return subs.Any(s => s.Kind == SubtitleKind.Holding); });
        Assert.True(ch.HasPending);
        ch.Cancel("取消本句");
        var buf = new float[160];
        for (int i = 0; i < 5; i++) { player.Read(buf, 0, buf.Length); Assert.All(buf, v => Assert.Equal(0f, v)); }
        await WaitUntil(() => { lock (done) return done.Count == 1; });
        Assert.Equal("取消本句", done.Single().Outcome);
        lock (subs) Assert.DoesNotContain(subs, s => s.Kind == SubtitleKind.Playing);
    }
}
