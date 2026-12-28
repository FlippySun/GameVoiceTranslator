using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>边说边翻：按着说话键时每识别出一个完整分句就先翻译播出。</summary>
public class StreamingTests
{
    /// <summary>能在按着键时给出分句终稿的假识别会话。</summary>
    private sealed class FakeSentenceAsr : ISentenceAsr
    {
        private readonly SortedDictionary<long, string> _finals = new();
        public event Action<string>? Partial;
        public event Action<long, string>? SentenceFinal;
        /// <summary>松键后才到的最后一个分句。</summary>
        public string? Tail;
        public double AudioSeconds => 1;

        public void Final(long id, string text)
        {
            lock (_finals) _finals[id] = text;
            Partial?.Invoke(All());
            SentenceFinal?.Invoke(id, text);
        }

        public void Interim(string text) => Partial?.Invoke(All() + text);

        private string All() { lock (_finals) return string.Concat(_finals.Values); }

        public void Push(ReadOnlySpan<float> s) { }
        public Task<string> FinishAsync(CancellationToken ct)
        {
            if (Tail != null) lock (_finals) _finals[_finals.Count == 0 ? 1 : _finals.Keys.Max() + 1] = Tail;
            return Task.FromResult(All());
        }
        public void Abort() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Tts(float value) : ITtsSession
    {
        public int SampleRate => 16000;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct)
        {
            for (int i = 0; i < 3; i++) { await Task.Delay(5, ct); onAudio(Enumerable.Repeat(value, 160).ToArray()); }
            return text.Length;
        }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Translator : ITranslator
    {
        public TaskCompletionSource? Gate;
        public readonly List<string> Seen = new();
        public async Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            lock (Seen) Seen.Add(text);
            if (Gate != null) await Gate.Task.WaitAsync(ct);
            return new TranslationResult("T:" + text, 1, 1);
        }
    }

    private sealed class Services(FakeSentenceAsr asr) : ISpeechServices
    {
        public readonly Translator T = new();
        /// <summary>合成会话还不知道要说什么，按创建顺序给不同的样本值，用来看播放顺序。</summary>
        private int _n;
        public ITranslator Translator => T;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) => asr;
        public ITtsSession PrepareTts(TtsVoice v) => new Tts(0.1f * Interlocked.Increment(ref _n));
    }

    private static (TranslationChannel ch, SpeechQueuePlayer player, Services svc, FakeSentenceAsr asr, List<LatencyRecord> done, List<SubtitleEvent> subs) Make(bool stream = true)
    {
        var asr = new FakeSentenceAsr();
        var svc = new Services(asr);
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions { Name = "发送", Direction = Direction.ZhToEn, StreamSentences = stream }, svc, player, new UsageMeter(new BudgetConfig()));
        var done = new List<LatencyRecord>();
        var subs = new List<SubtitleEvent>();
        ch.Completed += r => { lock (done) done.Add(r); };
        ch.Subtitle += e => { lock (subs) subs.Add(e); };
        return (ch, player, svc, asr, done, subs);
    }

    private static async Task<List<float>> DrainAsync(SpeechQueuePlayer p, Func<bool> finished, int maxMs = 3000)
    {
        var all = new List<float>();
        var buf = new float[160];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxMs)
        {
            p.Read(buf, 0, buf.Length);
            all.AddRange(buf.Where(v => v != 0));
            if (finished() && p.PendingCount == 0) break;
            await Task.Delay(2);
        }
        return all;
    }

    private static async Task WaitUntil(Func<bool> cond, int maxMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < maxMs) await Task.Delay(5);
    }

    [Fact]
    public async Task CompleteSentences_AreSentWhileHolding_InSpokenOrder()
    {
        var (ch, player, svc, asr, done, subs) = Make();
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "左边二楼有人。");
        // 按着键时第一句已经开始翻译（不用等松键）
        await WaitUntil(() => { lock (svc.T.Seen) return svc.T.Seen.Count == 1; });
        Assert.Equal("左边二楼有人。", svc.T.Seen[0]);
        asr.Final(2, "别冲。");
        asr.Tail = "等我到了再推。";
        ch.EndUtterance();

        var audio = await DrainAsync(player, () => { lock (done) return done.Count == 3; });
        Assert.Equal(new[] { "左边二楼有人。", "别冲。", "等我到了再推。" }, done.OrderBy(d => d.Id).Select(d => d.Source));
        Assert.All(done, d => Assert.Equal("done", d.Outcome));
        // 每句的样本值不同：播放顺序和说话顺序一致
        var order = audio.Select(v => MathF.Round(v, 2)).Distinct().ToList();
        Assert.Equal(3, order.Count);
        var bySentence = done.OrderBy(d => d.Id).Select(d => d.Id).ToList();
        Assert.Equal(bySentence, bySentence.OrderBy(x => x).ToList());
        // 三张卡片：编号不同，各自有原文
        Assert.Equal(3, subs.Where(s => s.Kind == SubtitleKind.Source).Select(s => s.UtteranceId).Distinct().Count());
    }

    [Fact]
    public async Task HalfSentence_WaitsForTheRest()
    {
        var (ch, player, svc, asr, done, _) = Make();
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "然后，");          // 没有句末标点：先不发
        await Task.Delay(50);
        lock (svc.T.Seen) Assert.Empty(svc.T.Seen);
        asr.Final(2, "下面一个人上。");   // 凑成完整的一句
        await WaitUntil(() => { lock (svc.T.Seen) return svc.T.Seen.Count == 1; });
        Assert.Equal("然后，下面一个人上。", svc.T.Seen[0]);
        ch.EndUtterance();
        await DrainAsync(player, () => { lock (done) return done.Count == 2; });
        // 松键后没剩下内容：那一句算空的，不会重复翻译
        lock (svc.T.Seen) Assert.Single(svc.T.Seen);
        Assert.Contains(done, d => d.Outcome == "empty");
    }

    [Fact]
    public async Task LongSentence_IsSentClauseByClause_WithoutAPause()
    {
        var (ch, player, svc, asr, done, _) = Make();
        ch.BeginUtterance(new float[160]);
        asr.Interim("我开一架飞机过去，你把");            // 后面刚接着说了两个字：还不发
        asr.Interim("我开一架飞机过去，你把我放到");
        await WaitUntil(() => { lock (svc.T.Seen) return svc.T.Seen.Count == 1; });
        Assert.Equal("我开一架飞机过去，", svc.T.Seen[0]);
        asr.Tail = "我开一架飞机过去，你把我放到空军基地。";
        ch.EndUtterance();
        await DrainAsync(player, () => { lock (done) return done.Count == 2; });
        // 松键后只翻没发过的部分
        lock (svc.T.Seen) Assert.Equal(new[] { "我开一架飞机过去，", "你把我放到空军基地。" }, svc.T.Seen);
    }

    [Theory]
    // 逗号处：分句够长、后面接着说了、连续两次一致才发
    [InlineData("我开一架飞机过去，你把我", "我开一架飞机过去，你", false, "我开一架飞机过去，")]
    [InlineData("我开一架飞机过去，你把我", "", false, "")]                       // 第一次看到
    [InlineData("我开一架飞机过去，你", "我开一架飞机过去，你", false, "")]        // 后面还没接几个字
    [InlineData("好的兄弟，我们走吧", "好的兄弟，我们走", false, "")]              // 分句太短
    [InlineData("如果你过来的话，记得带烟雾弹", "如果你过来的话，记得带", false, "")] // 条件句，主句在后面
    [InlineData("但是因为我的任务没做，我只能买", "但是因为我的任务没做，我只", false, "")]
    // 停顿处（识别给了分句终稿）
    [InlineData("别冲。", "", true, "别冲。")]
    [InlineData("然后。", "", true, "")]
    [InlineData("霰弹枪是。", "", true, "")]
    [InlineData("一个中国的。", "", true, "")]
    [InlineData("呃。", "", true, "")]
    public void NextSegment(string pending, string previous, bool paused, string expected)
        => Assert.Equal(expected, TranslationChannel.NextSegment(pending, previous, "zh", paused, clauses: true));

    [Fact]
    public void NextSegment_WithoutClauses_OnlyCutsAtPauses()
        => Assert.Equal("", TranslationChannel.NextSegment("我开一架飞机过去，你把我", "我开一架飞机过去，你", "zh", paused: false, clauses: false));

    [Theory]
    [InlineData("你。之前那个车。", "之前那个车。")]
    [InlineData("是。 啊，这是什么鬼？", "啊，这是什么鬼？")]
    [InlineData("你。", "你。")]          // 只说了这个就原样保留
    [InlineData("你好吗？", "你好吗？")]
    public void TrimStray(string text, string expected) => Assert.Equal(expected, TranslationChannel.TrimStray(text));

    [Fact]
    public async Task FillerOnlySentence_IsNotSentEarly()
    {
        var (ch, player, svc, asr, done, _) = Make();
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "呃。");
        await Task.Delay(50);
        lock (svc.T.Seen) Assert.Empty(svc.T.Seen);
        asr.Tail = "撤离点见。";
        ch.EndUtterance();
        await DrainAsync(player, () => { lock (done) return done.Count == 1; });
        Assert.Equal("呃。撤离点见。", svc.T.Seen.Single());
    }

    [Fact]
    public async Task Disabled_TranslatesOnlyAfterRelease()
    {
        var (ch, player, svc, asr, done, _) = Make(stream: false);
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "左边二楼有人。");
        await Task.Delay(50);
        lock (svc.T.Seen) Assert.Empty(svc.T.Seen);
        asr.Final(2, "别冲。");
        ch.EndUtterance();
        await DrainAsync(player, () => { lock (done) return done.Count == 1; });
        Assert.Equal("左边二楼有人。别冲。", svc.T.Seen.Single());
    }

    [Fact]
    public async Task Cancel_DropsSegmentsNotPlayedYet()
    {
        var (ch, player, svc, asr, done, _) = Make();
        svc.T.Gate = new TaskCompletionSource();   // 翻译卡住，还没播
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "左边二楼有人。");
        await WaitUntil(() => { lock (svc.T.Seen) return svc.T.Seen.Count == 1; });
        ch.Cancel("取消本句");
        svc.T.Gate.SetResult();
        var audio = await DrainAsync(player, () => { lock (done) return done.Count >= 1; }, 1000);
        Assert.Empty(audio);
        Assert.All(done, d => Assert.Equal("cancelled", d.Outcome));
    }

    [Fact]
    public async Task Partial_OnNewCard_HidesWhatWasAlreadySent()
    {
        var (ch, player, svc, asr, done, subs) = Make();
        ch.BeginUtterance(new float[160]);
        asr.Final(1, "左边二楼有人。");
        asr.Interim("别");
        var firstSource = subs.First(s => s.Kind == SubtitleKind.Source || s.Kind == SubtitleKind.Partial).UtteranceId;
        var last = subs.Last(s => s.Kind == SubtitleKind.Partial);
        Assert.Equal("别", last.Text);
        Assert.NotEqual(firstSource, last.UtteranceId);
        ch.EndUtterance();
        await DrainAsync(player, () => { lock (done) return done.Count == 2; });
    }

    [Theory]
    [InlineData("左边二楼有人。", true)]
    [InlineData("别冲！", true)]
    [InlineData("然后，", false)]
    [InlineData("呃。", false)]
    [InlineData("好。", false)]
    [InlineData("", false)]
    [InlineData("Two on the left.", true)]
    [InlineData("Go to the.", false)]
    public void IsCompleteSegment(string text, bool ok) => Assert.Equal(ok, TranslationChannel.IsCompleteSegment(text));

    [Theory]
    [InlineData("左边二楼有人。别冲", "左边二楼有人。", "别冲")]
    [InlineData("左边二楼有人，别冲", "左边二楼有人。", "别冲")]   // 重新识别时标点不一样
    [InlineData("别冲", "", "别冲")]
    [InlineData("我们去空军基地吧，你把我放下", "我们去空军基地，", "吧，你把我放下")]
    [InlineData("我们就去空军基地，你把我放下", "我们去空军基地，", "你把我放下")]   // 识别后来在前面多认出一个字
    [InlineData("左边二楼有人。", "左边二楼有人。", "")]
    public void RemoveSpokenPrefix(string text, string spoken, string expected)
        => Assert.Equal(expected, TranslationChannel.RemoveSpokenPrefix(text, spoken));
}
