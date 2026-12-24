using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>用假服务验证调度逻辑：顺序、取消、迟到结果、回声过滤。不需要网络和声卡。</summary>
public class ChannelTests
{
    private sealed class FakeAsr(Func<Task<string>> result, string? language = null, bool keepAudio = false) : IAsrSession
    {
        private readonly List<float> _audio = new();
        public string? Language => language;
        public float[] CapturedAudio => keepAudio ? _audio.ToArray() : [];
        public event Action<string>? Partial;
        public double AudioSeconds { get; private set; }
        public bool Aborted { get; private set; }
        public void Push(ReadOnlySpan<float> s) { AudioSeconds += s.Length / 16000.0; if (keepAudio) _audio.AddRange(s.ToArray()); Partial?.Invoke("..."); }
        public async Task<string> FinishAsync(CancellationToken ct) => await result().WaitAsync(ct);
        public void Abort() => Aborted = true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTts(float value, int chunks, IReadOnlyDictionary<string, float>? byText = null) : ITtsSession
    {
        public int SampleRate => 16000;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct)
        {
            if (byText != null && byText.TryGetValue(text, out var v)) value = v;
            for (int i = 0; i < chunks; i++)
            {
                await Task.Delay(5, ct);
                onAudio(Enumerable.Repeat(value, 160).ToArray());
            }
            return text.Length;
        }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTranslator : ITranslator
    {
        public Func<string, Task>? Gate;
        public async Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            if (Gate != null) await Gate(text).WaitAsync(ct);
            return new TranslationResult("T:" + text, 10, 5);
        }
    }

    private sealed class FakeServices : ISpeechServices
    {
        public readonly Queue<Func<Task<string>>> AsrResults = new();
        public readonly Queue<float> TtsValues = new();
        /// <summary>按译文指定合成的样本值（句子并发处理时，谁先开始合成不确定，按文本对应才稳定）。</summary>
        public readonly Dictionary<string, float> TtsByText = new();
        public readonly List<FakeAsr> Asrs = new();
        /// <summary>优先使用的识别 / 合成会话（模拟卡住、出错、带语种）。</summary>
        public readonly Queue<FakeAsr> AsrSessions = new();
        public readonly Queue<ITtsSession> TtsSessions = new();
        public FakeTranslator Fake { get; } = new();
        public ITranslator Translator => Fake;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r)
        {
            var a = AsrSessions.TryDequeue(out var s) ? s : new FakeAsr(AsrResults.Dequeue());
            Asrs.Add(a);
            return a;
        }
        /// <summary>每次建合成连接用的声音参数。</summary>
        public readonly List<TtsVoice> Voices = new();
        public ITtsSession PrepareTts(GVT.Core.Config.TtsVoice v)
        {
            lock (Voices) Voices.Add(v);
            return TtsSessions.TryDequeue(out var t) ? t : new FakeTts(TtsValues.TryDequeue(out var x) ? x : 0f, 3, TtsByText);
        }
    }

    /// <summary>永远不出声的合成（模拟卡住）。</summary>
    private sealed class SilentTts : ITtsSession
    {
        public int SampleRate => 16000;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>前面还排着很多没播完的中文时，后面的句子读快一点，追上了恢复原速；备用合成用这一句的声音。</summary>
    [Fact]
    public async Task Backlog_SpeaksFaster_ThenRecovers()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh, backupMs: 200);
        ch.Options.CatchUp = true;
        ch.Options.Tts = new TtsVoice("cosyvoice-x", "v", 1.0, null, null);
        var queued = player.Enqueue(999, ch.Epoch);
        player.Append(queued, new float[16000 * 3].Select(_ => 0.1f).ToArray());
        player.Complete(queued);

        // 积压时：预热的连接是原速，合成时换成快的；快的那条卡住，备用也得是快的
        svc.TtsSessions.Enqueue(new FakeTts(0f, 0));
        svc.TtsSessions.Enqueue(new SilentTts());
        svc.AsrResults.Enqueue(() => Task.FromResult("Two on the left side."));
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await DrainAsync(player, 5000);
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("done", done[0].Outcome);
        Assert.Equal([1.0, 1.25, 1.25], svc.Voices.Select(v => Math.Round(v.Rate, 2)));

        // 追上了：原速
        svc.Voices.Clear();
        svc.AsrResults.Enqueue(() => Task.FromResult("Push the bridge now."));
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await DrainAsync(player, 5000);
        await WaitFor(() => done.Count == 2, player);
        Assert.Equal([1.0], svc.Voices.Select(v => Math.Round(v.Rate, 2)));
    }

    /// <summary>喊得比平时响很多的那句：英文读快一点、响一点；平常说话、或关掉开关时不变。</summary>
    [Fact]
    public async Task Shouting_SpeaksFasterAndLouder()
    {
        var meter = new UrgencyMeter();
        for (int i = 0; i < 6; i++) meter.Learn(new SpeechEnergy(-30, 1.0, 5));
        var (ch, player, svc, done) = Make(urgency: meter);
        ch.Options.Tts = new TtsVoice("cosyvoice-x", "v", 1.0, null, null);

        async Task Say(float level)
        {
            svc.Voices.Clear();
            int before = done.Count;
            svc.AsrResults.Enqueue(() => Task.FromResult("快跑快跑"));
            svc.TtsValues.Enqueue(0.3f);
            ch.BeginUtterance(new float[160]);
            ch.PushAudio(Enumerable.Repeat(level, 16000).ToArray());
            ch.EndUtterance();
            await DrainAsync(player, 5000);
            await WaitFor(() => done.Count == before + 1, player);
        }

        await Say(0.2f); // -14 dB，比平时响 16 分贝
        Assert.Equal([(1.15, 70)], svc.Voices.Select(v => (Math.Round(v.Rate, 2), v.Volume)));
        await Say(0.03f); // -30 dB，平常音量
        Assert.Equal([(1.0, 50)], svc.Voices.Select(v => (Math.Round(v.Rate, 2), v.Volume)));
        ch.Options.MatchTone = false;
        await Say(0.2f);
        Assert.Equal([(1.0, 50)], svc.Voices.Select(v => (Math.Round(v.Rate, 2), v.Volume)));
    }

    /// <summary>队友找我的话：播报前先响提示音、字幕带标记；提示音不进重听记录。闲聊不响。</summary>
    [Fact]
    public async Task AskedYou_ChimesFirst_AndStaysOutOfReplay()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh);
        ch.Options.AddressedToMe = s => AddressedToMe.Check(s);
        var marks = new List<bool>();
        ch.Subtitle += e => { if (e.Kind == SubtitleKind.Translation) lock (marks) marks.Add(e.AskedYou); };
        var replay = new List<float[]>();
        ch.AudioReady += (_, pcm) => { lock (replay) replay.Add(pcm); };

        async Task<List<float>> Say(string english, int count)
        {
            svc.AsrResults.Enqueue(() => Task.FromResult(english));
            svc.TtsValues.Enqueue(0.3f);
            ch.BeginUtterance(new float[160]);
            ch.EndUtterance();
            var played = await DrainAsync(player, 5000);
            await WaitFor(() => done.Count == count, player);
            return played;
        }

        var asked = await Say("Can you res me?", 1);
        Assert.True(asked.FindIndex(v => Math.Abs(v - 0.3f) < 0.001f) > 1000); // 前面是提示音
        await WaitFor(() => replay.Count == 1, player);
        Assert.All(replay[0], v => Assert.Equal(0.3f, v, 3));

        var chatter = await Say("They are pushing the bridge.", 2);
        Assert.All(chatter, v => Assert.Equal(0.3f, v, 3));
        Assert.Equal([true, false], marks);
    }

    /// <summary>按住说原声发出的话：只识别成文字记一笔，不翻译不合成。</summary>
    [Fact]
    public async Task RawVoice_IsRecorded_WithoutTranslating()
    {
        var (ch, _, svc, done) = Make();
        svc.AsrResults.Enqueue(() => Task.FromResult("能听到我说话吗？"));
        var events = new List<SubtitleEvent>();
        ch.Subtitle += events.Add;

        await ch.RecordRawVoice(new float[16000], new float[16000], recognize: true);

        var r = Assert.Single(done);
        Assert.Equal(("raw", "能听到我说话吗？", "", 1.0), (r.Outcome, r.Source, r.Translation, r.AudioSeconds));
        Assert.All(events, e => Assert.Equal(SubtitleKind.Raw, e.Kind));
        Assert.Equal([true, false], events.Select(e => e.Pending));
        Assert.Equal("能听到我说话吗？", events[^1].Text);
        Assert.Empty(svc.Voices);
    }

    [Fact]
    public async Task RawVoice_NotRecognized_KeepsItsLength()
    {
        var (ch, _, svc, done) = Make();
        var events = new List<SubtitleEvent>();
        ch.Subtitle += events.Add;

        await ch.RecordRawVoice(new float[32000], new float[32000], recognize: false);

        Assert.Equal("", Assert.Single(done).Source);
        Assert.Equal("原声 2.0 秒", events[^1].Text);
        Assert.False(events[^1].Pending);
        Assert.Empty(svc.Asrs);
    }

    private static (TranslationChannel ch, SpeechQueuePlayer player, FakeServices svc, List<LatencyRecord> done) Make(
        Direction? dir = null, bool skipIfTarget = false, int backupMs = 1200, bool englishCheck = false, UrgencyMeter? urgency = null)
    {
        var svc = new FakeServices();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var ch = new TranslationChannel(new ChannelOptions
            {
                Name = "t", Direction = dir ?? Direction.ZhToEn, Incoming = dir == Direction.EnToZh, SkipIfAlreadyTarget = skipIfTarget,
                AsrBackupAfterMs = backupMs, MtBackupAfterMs = backupMs, TtsBackupAfterMs = backupMs,
                CheckMainLanguage = englishCheck, Urgency = urgency, MatchTone = urgency != null,
            },
            svc, player, new UsageMeter(new BudgetConfig()));
        var done = new List<LatencyRecord>();
        ch.Completed += r => { lock (done) done.Add(r); };
        return (ch, player, svc, done);
    }

    private static async Task<List<float>> DrainAsync(SpeechQueuePlayer p, int maxMs = 2000)
    {
        var all = new List<float>();
        var buf = new float[160];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxMs)
        {
            p.Read(buf, 0, buf.Length);
            all.AddRange(buf.Where(v => v != 0));
            if (p.PendingCount == 0 && all.Count > 0) break;
            await Task.Delay(2);
        }
        return all;
    }

    [Fact]
    public async Task FullSentence_IsTranslatedAndPlayed()
    {
        var (ch, player, svc, done) = Make();
        svc.AsrResults.Enqueue(() => Task.FromResult("左边二楼"));
        svc.TtsValues.Enqueue(0.3f);
        string? translated = null;
        ch.Translated += t => translated = t;

        ch.BeginUtterance(new float[1600]);
        ch.PushAudio(new float[3200]);
        ch.EndUtterance();

        var audio = await DrainAsync(player);
        Assert.Equal("T:左边二楼", translated);
        Assert.Equal(480, audio.Count);
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("done", done[0].Outcome);
        Assert.NotNull(done[0].EndToPlayMs);
    }

    [Fact]
    public async Task Cancel_DropsLateAsrResult_NothingIsPlayed()
    {
        var (ch, player, svc, done) = Make();
        var asrGate = new TaskCompletionSource<string>();
        svc.AsrResults.Enqueue(() => asrGate.Task);
        svc.TtsValues.Enqueue(0.3f);

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        ch.Cancel("取消本句");
        asrGate.SetResult("冲进去"); // 迟到的结果

        var audio = await DrainAsync(player, 300);
        Assert.Empty(audio);
        await WaitFor(() => done.Count == 1, player);
        Assert.NotEqual("done", done[0].Outcome);
    }

    [Fact]
    public async Task Cancel_DuringTranslation_DropsResult_ButNextSentenceStillWorks()
    {
        var (ch, player, svc, done) = Make();
        var trGate = new TaskCompletionSource();
        svc.Fake.Gate = t => t == "第一句" ? trGate.Task : Task.CompletedTask;
        svc.AsrResults.Enqueue(() => Task.FromResult("第一句"));
        svc.AsrResults.Enqueue(() => Task.FromResult("第二句"));
        svc.TtsByText["T:第一句"] = 0.1f;
        svc.TtsByText["T:第二句"] = 0.2f;

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await Task.Delay(30);
        ch.Cancel("取消本句");
        trGate.SetResult();

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        var audio = await DrainAsync(player);
        Assert.NotEmpty(audio);
        Assert.All(audio, v => Assert.Equal(0.2f, v, 4));
    }

    [Fact]
    public async Task SecondSentence_WaitsForFirst_KeepsOrder()
    {
        var (ch, player, svc, _) = Make();
        var slowAsr = new TaskCompletionSource<string>();
        svc.AsrResults.Enqueue(() => slowAsr.Task);
        svc.AsrResults.Enqueue(() => Task.FromResult("第二句"));
        // 按译文对应样本值：两句并行处理，哪句先拿到合成会话不确定
        svc.TtsByText["T:第一句"] = 0.1f;
        svc.TtsByText["T:第二句"] = 0.2f;

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await Task.Delay(100); // 第二句已经合成完
        slowAsr.SetResult("第一句");

        var audio = await DrainAsync(player);
        Assert.Equal(960, audio.Count);
        Assert.All(audio.Take(480), v => Assert.Equal(0.1f, v, 4));
        Assert.All(audio.Skip(480), v => Assert.Equal(0.2f, v, 4));
    }

    [Fact]
    public async Task EchoFilter_DropsOwnTranslationComingBack()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh);
        var echo = new EchoGuard(0.6, 10);
        echo.AddOutgoing("Two enemies on the left, second floor.");
        ch.ShouldDropSource = echo.IsEcho;
        svc.AsrResults.Enqueue(() => Task.FromResult("two enemies on the left second floor"));
        svc.TtsValues.Enqueue(0.3f);

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("echo", done[0].Outcome);
        Assert.Empty(await DrainAsync(player, 100));
    }

    [Fact]
    public async Task Receive_ChineseSpeech_IsNotRetranslated()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh, skipIfTarget: true);
        svc.AsrResults.Enqueue(() => Task.FromResult("兄弟们我在B点"));
        svc.TtsValues.Enqueue(0.3f);
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("already-target", done[0].Outcome);
    }

    [Fact]
    public async Task EmptyRecognition_IsDroppedQuietly()
    {
        var (ch, player, svc, done) = Make();
        svc.AsrResults.Enqueue(() => Task.FromResult("。"));
        svc.TtsValues.Enqueue(0.3f);
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("empty", done[0].Outcome);
    }

    [Fact]
    public void DisabledChannel_IgnoresAudio()
    {
        var (ch, _, svc, _) = Make();
        ch.Enabled = false;
        ch.BeginUtterance(new float[160]);
        Assert.Empty(svc.Asrs);
        Assert.Equal(ChannelStage.Off, ch.Stage);
    }

    /// <summary>合成服务卡住不出声：用新连接并行再合成，播出的是后备那份的声音，两份不会混在一起。</summary>
    [Fact]
    public async Task TtsStuck_BackupSessionIsPlayed()
    {
        var (ch, player, svc, done) = Make(backupMs: 100);
        svc.AsrResults.Enqueue(() => Task.FromResult("左边"));
        svc.TtsSessions.Enqueue(new HangingTts());
        svc.TtsSessions.Enqueue(new FakeTts(0.4f, 3));

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();

        var audio = await DrainAsync(player);
        Assert.Equal(480, audio.Count);
        Assert.All(audio, v => Assert.Equal(0.4f, v));
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("done", done[0].Outcome);
    }

    /// <summary>识别结果迟迟不来：用缓存音频换新连接再识别，不用等满超时。</summary>
    [Fact]
    public async Task AsrSlow_BackupRecognitionIsUsed()
    {
        var (ch, player, svc, done) = Make(backupMs: 100);
        svc.AsrSessions.Enqueue(new FakeAsr(() => new TaskCompletionSource<string>().Task, keepAudio: true));
        svc.AsrResults.Enqueue(() => Task.FromResult("右边"));
        string? translated = null;
        ch.Translated += t => translated = t;

        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();

        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("T:右边", translated);
        Assert.Equal("done", done[0].Outcome);
    }

    /// <summary>重试识别出的语种以重试为准（原会话说是英文，重试认出是瑞典语 → 不播报）。</summary>
    [Fact]
    public async Task AsrRetry_UsesTheRetrysLanguage()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh, backupMs: 100);
        svc.AsrSessions.Enqueue(new FakeAsr(() => Task.FromException<string>(new DashScopeException("断开")), "en", keepAudio: true));
        svc.AsrSessions.Enqueue(new FakeAsr(() => Task.FromResult("Hej hej, vad gör du?"), "sv"));

        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();

        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("other-language", done[0].Outcome);
    }

    /// <summary>翻译请求卡住：并行再发一次，用先回来的那份。</summary>
    [Fact]
    public async Task TranslationSlow_BackupRequestIsUsed()
    {
        var (ch, player, svc, done) = Make(backupMs: 100);
        int calls = 0;
        svc.Fake.Gate = _ => Interlocked.Increment(ref calls) == 1 ? Task.Delay(Timeout.Infinite) : Task.CompletedTask;
        svc.AsrResults.Enqueue(() => Task.FromResult("上楼"));
        svc.TtsValues.Enqueue(0.2f);

        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();

        var audio = await DrainAsync(player);
        Assert.Equal(480, audio.Count);
        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("done", done[0].Outcome);
        Assert.Equal(2, calls);
    }

    /// <summary>自动判断把英文的 Three 认成了中文“对”：用指定英文那一路的结果翻译播报，而不是当成“对方说中文”丢掉。</summary>
    [Fact]
    public async Task EnglishMisheardAsChinese_UsesTheEnglishReading()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh, skipIfTarget: true, englishCheck: true);
        svc.AsrSessions.Enqueue(new FakeAsr(() => Task.FromResult("对。"), "zh"));
        svc.AsrSessions.Enqueue(new FakeAsr(() => Task.FromResult("Three."), "en"));
        string? translated = null;
        ch.Translated += t => translated = t;

        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();

        await WaitFor(() => done.Count == 1, player);
        Assert.Equal("T:Three.", translated);
        Assert.Equal("done", done[0].Outcome);
    }

    /// <summary>自动判断就是英文时直接用，不等英文那一路（那一路卡住也不影响）。</summary>
    [Fact]
    public async Task AutoSaysEnglish_DoesNotWaitForTheEnglishSession()
    {
        var (ch, player, svc, done) = Make(Direction.EnToZh, skipIfTarget: true, englishCheck: true);
        svc.AsrSessions.Enqueue(new FakeAsr(() => Task.FromResult("Push left."), "en"));
        svc.AsrSessions.Enqueue(new FakeAsr(() => new TaskCompletionSource<string>().Task, "en"));

        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();

        await WaitFor(() => done.Count == 1, player, 1000);
        Assert.Equal("done", done[0].Outcome);
        Assert.Equal("Push left.", done[0].Source);
    }

    private sealed class HangingTts : ITtsSession
    {
        public int SampleRate => 16000;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>等待条件成立；期间像真实音频线程一样持续读取播放队列。</summary>
    private static async Task WaitFor(Func<bool> cond, SpeechQueuePlayer player, int ms = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var buf = new float[160];
        while (!cond() && sw.ElapsedMilliseconds < ms) { player.Read(buf, 0, buf.Length); await Task.Delay(5); }
        Assert.True(cond(), "等待超时");
    }

    [Fact]
    public async Task Offline_SkipsSentences_AndKeyErrorsAreReadable()
    {
        var (ch, _, svc, done) = Make();
        bool offline = true;
        var failed = new List<FailureKind>();
        ch.IsOffline = () => offline;
        ch.Failed = ex => { var k = ServiceFailure.Classify(ex); failed.Add(k); return k; };
        var events = new System.Collections.Concurrent.ConcurrentQueue<SubtitleEvent>();
        ch.Subtitle += events.Enqueue;
        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();
        Assert.Empty(svc.Asrs);
        Assert.Equal(SubtitleKind.Info, Assert.Single(events).Kind);

        offline = false;
        for (int i = 0; i < 2; i++) svc.AsrResults.Enqueue(() => Task.FromException<string>(new DashScopeException("识别失败 Arrearage: x")));
        ch.BeginUtterance(new float[1600]);
        ch.EndUtterance();
        for (int i = 0; i < 400 && !events.Any(e => e.Kind == SubtitleKind.Error); i++) await Task.Delay(5);
        Assert.Equal([FailureKind.Arrears], failed);
        Assert.EndsWith("阿里云账号欠费", events.Last(e => e.Kind == SubtitleKind.Error).Text);
    }
}
