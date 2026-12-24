using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>1.0.5 接收方向提速：推测翻译、短报点快查、短句译音缓存、停顿信号。</summary>
public class LatencyTests
{
    private sealed class PartialAsr(Func<Task<string>> result) : IAsrSession
    {
        public string? Language => "en";
        public float[] CapturedAudio => [];
        public event Action<string>? Partial;
        public double AudioSeconds => 1;
        public void Push(ReadOnlySpan<float> s) { }
        public void Raise(string text) => Partial?.Invoke(text);
        public async Task<string> FinishAsync(CancellationToken ct) => await result().WaitAsync(ct);
        public void Abort() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingTts : ITtsSession
    {
        public int SampleRate => 16000;
        public static int Calls;
        public async Task<int> SpeakAsync(string text, Action<float[]> onAudio, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            for (int i = 0; i < 3; i++) { await Task.Delay(5, ct); onAudio(Enumerable.Repeat(0.2f, 160).ToArray()); }
            return text.Length;
        }
        public Task CancelAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingTranslator : ITranslator
    {
        public readonly List<(string Text, IReadOnlyList<string> Context)> Calls = new();
        public readonly List<CancellationToken> Tokens = new();
        public TaskCompletionSource? Gate;
        public async Task<TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct)
        {
            lock (Calls) { Calls.Add((text, ctx.ToList())); Tokens.Add(ct); }
            if (Gate != null) await Gate.Task.WaitAsync(ct);
            return new TranslationResult("译:" + text, 10, 5);
        }
    }

    private sealed class Services : ISpeechServices
    {
        public readonly Queue<PartialAsr> Asrs = new();
        public RecordingTranslator Fake { get; } = new();
        public ITranslator Translator => Fake;
        public int TtsSampleRate => 16000;
        public IAsrSession StartAsr(AsrRequest r) => Asrs.Dequeue();
        public ITtsSession PrepareTts(TtsVoice v) => new CountingTts();
    }

    private static (TranslationChannel Ch, SpeechQueuePlayer Player, Services Svc, List<LatencyRecord> Done) Make(Glossary? glossary = null, bool quick = false, TranslationCache? cache = null)
    {
        var svc = new Services();
        var player = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true };
        var g = glossary ?? new Glossary();
        var ch = new TranslationChannel(new ChannelOptions
        {
            Name = "接收",
            Direction = Direction.EnToZh, Incoming = true,
            FilterBackchannel = true,
            SkipIfAlreadyTarget = true,
            Speculate = true,
            MaxSpeculations = 2,
            Quick = quick ? new QuickTranslations(g, cache) : null,
            ClipCache = quick ? new SpeechClipCache() : null,
            KeepSingleWords = new HashSet<string>(g.Callouts.Keys, StringComparer.OrdinalIgnoreCase),
            Tts = new TtsVoice("m", "v", 1.0, null, null),
        }, svc, player, new UsageMeter(new BudgetConfig()));
        var done = new List<LatencyRecord>();
        ch.Completed += r => { lock (done) done.Add(r); };
        return (ch, player, svc, done);
    }

    private static async Task DrainUntil(SpeechQueuePlayer p, Func<bool> cond, int maxMs = 3000)
    {
        var buf = new float[160];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < maxMs) { p.Read(buf, 0, buf.Length); await Task.Delay(2); }
        Assert.True(cond(), "等待超时");
    }

    private static PartialAsr Asr(Services svc, string final)
    {
        var a = new PartialAsr(() => Task.FromResult(final));
        svc.Asrs.Enqueue(a);
        return a;
    }

    [Fact]
    public async Task Speculation_SameFinalText_TranslatesOnlyOnce()
    {
        var (ch, player, svc, done) = Make();
        var asr = Asr(svc, "Two on the left, second floor.");
        ch.BeginUtterance(new float[160]);
        asr.Raise("two on the left second floor");
        ch.SpeechPaused(200);
        await Task.Delay(30);
        Assert.Single(svc.Fake.Calls); // 停顿时已经先翻了
        ch.EndUtterance();

        await DrainUntil(player, () => done.Count == 1);
        Assert.Single(svc.Fake.Calls);
        Assert.Equal("hit", done[0].Speculation);
        Assert.Equal("done", done[0].Outcome);
        Assert.Equal("译:two on the left second floor", done[0].Translation);
        Assert.NotNull(done[0].SpeechEndToPlayMs);
        Assert.True(done[0].SpeechEndToPlayMs >= done[0].EndToPlayMs);
    }

    [Fact]
    public async Task Speculation_Hit_PlaysTheAudioSynthesizedDuringThePause()
    {
        var (ch, player, svc, done) = Make();
        int before = CountingTts.Calls;
        var asr = Asr(svc, "Sniper on the rooftop.");
        ch.BeginUtterance(new float[160]);
        asr.Raise("Sniper on the rooftop");
        ch.SpeechPaused(200);
        await Task.Delay(80); // 推测的译文回来后马上开始合成
        Assert.Equal(1, CountingTts.Calls - before);
        ch.EndUtterance();

        await DrainUntil(player, () => done.Count == 1);
        Assert.Equal("hit", done[0].Speculation);
        Assert.Equal("done", done[0].Outcome);
        Assert.Equal(1, CountingTts.Calls - before); // 没有再合成一次
    }

    [Fact]
    public async Task Speculation_Miss_DoesNotPlayTheEarlyAudio()
    {
        var (ch, player, svc, done) = Make();
        int before = CountingTts.Calls;
        var asr = Asr(svc, "Sniper on the rooftop, north.");
        ch.BeginUtterance(new float[160]);
        asr.Raise("Sniper on the rooftop");
        ch.SpeechPaused(200);
        await Task.Delay(80);
        ch.EndUtterance();

        await DrainUntil(player, () => done.Count == 1);
        Assert.Equal("miss", done[0].Speculation);
        Assert.Equal("译:Sniper on the rooftop, north.", done[0].Translation);
        Assert.Equal(2, CountingTts.Calls - before); // 提前合成的那段作废，按最终译文重新合成
    }

    [Fact]
    public async Task Speculation_DifferentFinalText_IsDiscardedAndRetranslated()
    {
        var (ch, player, svc, done) = Make();
        var asr = Asr(svc, "Two on the left, third floor.");
        ch.BeginUtterance(new float[160]);
        asr.Raise("Two on the left second floor");
        ch.SpeechPaused(200);
        await Task.Delay(30);
        ch.EndUtterance();

        await DrainUntil(player, () => done.Count == 1);
        Assert.Equal(2, svc.Fake.Calls.Count);
        Assert.Equal("miss", done[0].Speculation);
        Assert.Equal("译:Two on the left, third floor.", done[0].Translation);
    }

    [Fact]
    public async Task Speculation_SpeechResumes_CancelsPendingTranslation()
    {
        var (ch, _, svc, _) = Make();
        svc.Fake.Gate = new TaskCompletionSource();
        var asr = Asr(svc, "Two on the left and one behind.");
        ch.BeginUtterance(new float[160]);
        asr.Raise("Two on the left");
        ch.SpeechPaused(200);
        await Task.Delay(30);
        ch.SpeechResumed();
        await Task.Delay(30);
        Assert.True(svc.Fake.Tokens[0].IsCancellationRequested);
    }

    [Fact]
    public async Task Speculation_PartialUpdatedDuringPause_SpeculatesAgain_UpToTheLimit()
    {
        var (ch, _, svc, _) = Make();
        svc.Fake.Gate = new TaskCompletionSource();
        var asr = Asr(svc, "x");
        ch.BeginUtterance(new float[160]);
        asr.Raise("Two on the left");
        ch.SpeechPaused(200);
        // 等第一次真的发出去：机器忙时它可能还没开始就被下面那次取代，那样本来就不会发
        for (int i = 0; i < 400; i++) { lock (svc.Fake.Calls) if (svc.Fake.Calls.Count > 0) break; await Task.Delay(5); }
        asr.Raise("Two on the left!");          // 只差标点：不重复推测
        asr.Raise("Two on the left building");  // 识别补上了最后一个词：再推测一次
        asr.Raise("Two on the left building now"); // 已到上限
        for (int i = 0; i < 400; i++) { lock (svc.Fake.Calls) if (svc.Fake.Calls.Count > 1) break; await Task.Delay(5); }
        await Task.Delay(50);
        Assert.Equal(2, svc.Fake.Calls.Count);
        Assert.True(svc.Fake.Tokens[0].IsCancellationRequested); // 旧的那次取消
    }

    [Fact]
    public async Task Speculation_DoesNotPolluteContext()
    {
        var (ch, player, svc, done) = Make();
        var a1 = Asr(svc, "Push the building now.");
        ch.BeginUtterance(new float[160]);
        a1.Raise("Something else entirely");
        ch.SpeechPaused(200);
        await Task.Delay(30);
        ch.EndUtterance();
        await DrainUntil(player, () => done.Count == 1);

        var a2 = Asr(svc, "Fall back to the car.");
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await DrainUntil(player, () => done.Count == 2);

        var last = svc.Fake.Calls.Last(c => c.Text == "Fall back to the car.");
        Assert.Equal(new[] { "Push the building now." }, last.Context);
    }

    [Theory]
    [InlineData("yeah")]          // 语气词
    [InlineData("go to the")]     // 停在虚词上
    [InlineData("左边有人")]       // 已经是中文
    public async Task Speculation_SkipsWhatWouldBeFiltered(string partial)
    {
        var (ch, _, svc, _) = Make();
        var asr = Asr(svc, partial);
        ch.BeginUtterance(new float[160]);
        asr.Raise(partial);
        ch.SpeechPaused(200);
        await Task.Delay(30);
        Assert.Empty(svc.Fake.Calls);
    }

    private static Glossary CalloutGlossary() => new()
    {
        Callouts = new Dictionary<string, string> { ["left"] = "左边", ["one shot"] = "残血了", ["behind you"] = "你身后" },
        Entries = [new GlossaryEntry { En = "chopper", Zh = "直升机" }],
    };

    [Fact]
    public async Task Quick_Callout_SkipsTheModel_AndReusesSpeechNextTime()
    {
        var (ch, player, svc, done) = Make(CalloutGlossary(), quick: true);
        int before = CountingTts.Calls;
        foreach (var said in new[] { "Left!", "uh, left." })
        {
            Asr(svc, said);
            ch.BeginUtterance(new float[160]);
            ch.EndUtterance();
            var n = done.Count + 1;
            await DrainUntil(player, () => done.Count == n);
        }
        Assert.Empty(svc.Fake.Calls);
        Assert.All(done, r => Assert.Equal("callout", r.Quick));
        Assert.All(done, r => Assert.Equal("左边", r.Translation));
        Assert.Equal("done", done[1].Outcome);
        Assert.Equal(1, CountingTts.Calls - before); // 第二次直接播缓存的声音
    }

    [Fact]
    public async Task Quick_WholeTerm_And_NotForLongerSentences()
    {
        var (ch, player, svc, done) = Make(CalloutGlossary(), quick: true);
        Asr(svc, "Chopper.");
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await DrainUntil(player, () => done.Count == 1);
        Assert.Equal("term", done[0].Quick);
        Assert.Equal("直升机", done[0].Translation);

        Asr(svc, "The chopper is on the left side.");
        ch.BeginUtterance(new float[160]);
        ch.EndUtterance();
        await DrainUntil(player, () => done.Count == 2);
        Assert.Equal("", done[1].Quick);
        Assert.Single(svc.Fake.Calls);
    }

    [Theory]
    [InlineData("Left!", "left")]
    [InlineData("  Uh, LEFT... ", "left")]
    [InlineData("left left left", "left")]
    [InlineData("Behind you, bro!", "behind you")]
    [InlineData("He's one-shot?", "he's one shot ?")]
    [InlineData("okay", "okay")]                 // 只剩语气词时保留原样
    [InlineData("He’s down", "he's down")]
    public void Normalize_Works(string input, string expected) => Assert.Equal(expected, QuickTranslations.Normalize(input));

    [Fact]
    public void Quick_QuestionIsNotATerm()
    {
        var q = new QuickTranslations(CalloutGlossary(), null);
        Assert.True(q.TryLookup("Chopper", out _, out _));
        Assert.False(q.TryLookup("Chopper?", out _, out _));
        Assert.False(q.TryLookup("go to the chopper now", out _, out _)); // 超过三个词
    }

    [Fact]
    public void Cache_NeedsTwoIdenticalResults_AndScopeChangeInvalidates()
    {
        var g = CalloutGlossary();
        var cache = new TranslationCache(null, "fp");
        var q = new QuickTranslations(g, cache);
        q.Observe("Rotate B", "转 B 点", TranslationConfidence.High);
        Assert.False(q.TryLookup("rotate b", out _, out _));
        q.Observe("rotate B.", "转 B 点", TranslationConfidence.High);
        Assert.True(q.TryLookup("Rotate B!", out var t, out var how));
        Assert.Equal(("转 B 点", "cache"), (t, how));

        // 翻译不一样了：重新计数
        q.Observe("rotate b", "去 B 点", TranslationConfidence.High);
        Assert.False(q.TryLookup("rotate b", out _, out _));

        // 没把握的结果不收
        q.Observe("hold A", "守 A", TranslationConfidence.Low);
        q.Observe("hold A", "守 A", TranslationConfidence.Low);
        Assert.False(q.TryLookup("hold A", out _, out _));

        // 术语变了：以前的全部不算
        q.Observe("hold B", "守 B", TranslationConfidence.High);
        q.Observe("hold B", "守 B", TranslationConfidence.High);
        Assert.True(q.TryLookup("hold B", out _, out _));
        g.ReplaceWith(new Glossary { Entries = [new GlossaryEntry { En = "plate", Zh = "甲板" }] });
        Assert.False(q.TryLookup("hold B", out _, out _));
    }

    [Fact]
    public void Cache_ForgetAndPersistence()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvt-cache-{Guid.NewGuid():N}.json");
        try
        {
            var g = CalloutGlossary();
            var q = new QuickTranslations(g, new TranslationCache(path, "fp1"));
            q.Observe("hold B", "守 B", TranslationConfidence.High);
            q.Observe("hold B", "守 B", TranslationConfidence.High);
            q.Observe("push A", "推 A", TranslationConfidence.High);
            q.Observe("push A", "推 A", TranslationConfidence.High);
            q.Forget("push a!");
            q.Cache!.Save();

            var again = new QuickTranslations(g, new TranslationCache(path, "fp1"));
            Assert.True(again.TryLookup("hold b", out _, out _));
            Assert.False(again.TryLookup("push a", out _, out _));

            // 提示词指纹变了：整个作废
            var other = new QuickTranslations(g, new TranslationCache(path, "fp2"));
            Assert.False(other.TryLookup("hold b", out _, out _));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cache_EvictsLeastRecentlyUsed()
    {
        var cache = new TranslationCache(null, "fp");
        for (int i = 0; i < TranslationCache.MaxEntries + 10; i++) cache.Observe("k" + i, "v", "s");
        Assert.Equal(TranslationCache.MaxEntries, cache.Count);
    }

    [Fact]
    public void TermStore_MergesCalloutsAlongExtends()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gvt-terms-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "packs"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "packs", "base-x.json"), """
                {"Id":"base-x","Name":"B","Entries":[{"Zh":"甲","En":"armor"}],"Callouts":{"Left!":"左边","rotate":"转点","push":"冲"}}
                """);
            File.WriteAllText(Path.Combine(dir, "packs", "game-x.json"), """
                {"Id":"game-x","Name":"G","Extends":"base-x","Entries":[{"Zh":"乙","En":"beta"}],"Callouts":{"rotate":"换点","push":""}}
                """);
            var store = new TermStore(dir);
            var g = store.Build("game-x", "");
            Assert.Equal("左边", g.Callouts["left"]);
            Assert.Equal("换点", g.Callouts["rotate"]);   // 后面的包覆盖
            Assert.False(g.Callouts.ContainsKey("push")); // 留空 = 取消继承来的
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ScriptedVad(params float[] probs) : IVoiceDetector
    {
        private int _i;
        public string Name => "scripted";
        public float Process(ReadOnlySpan<float> frame) => _i < probs.Length ? probs[_i++] : 0f;
        public void Reset() { }
        public void Dispose() { }
    }

    [Fact]
    public void Vad_SignalsPauseOnceAndResume()
    {
        // 每帧 32 ms：5 帧说话 → 8 帧静音（第 7 帧到 200 ms，触发停顿）→ 说话（恢复）→ 静音到结束
        var probs = Enumerable.Repeat(0.9f, 5).Concat(Enumerable.Repeat(0.1f, 8)).Concat(Enumerable.Repeat(0.9f, 3)).Concat(Enumerable.Repeat(0.1f, 20)).ToArray();
        var seg = new VadSegmenter(new ScriptedVad(probs), new VadConfig { MinSpeechMs = 96, EndSilenceMs = 450 }) { PauseMs = 200 };
        var events = new List<string>();
        seg.SpeechStart += _ => events.Add("start");
        seg.SpeechPause += ms => events.Add("pause:" + ms);
        seg.SpeechResume += () => events.Add("resume");
        seg.SpeechEnd += () => events.Add("end");
        seg.Push(new float[512 * probs.Length]);
        Assert.Equal(new[] { "start", "pause:192", "resume", "pause:192", "end" }, events);
    }
}
