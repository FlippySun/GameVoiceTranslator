using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>备用请求（Hedge）和播放队列的“队首卡住就先播后面的”。</summary>
public class HedgeTests
{
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task FastPrimary_NoBackup()
    {
        int backups = 0;
        var r = await Hedge.RunAsync(_ => Task.FromResult(1), _ => { backups++; return Task.FromResult(2); }, After, CancellationToken.None);
        Assert.Equal(1, r);
        Assert.Equal(0, backups);
    }

    [Fact]
    public async Task SlowPrimary_BackupWins_PrimaryCancelled()
    {
        var primaryCancelled = new TaskCompletionSource();
        var r = await Hedge.RunAsync(async ct =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { primaryCancelled.TrySetResult(); throw; }
            return 1;
        }, _ => Task.FromResult(2), After, CancellationToken.None);
        Assert.Equal(2, r);
        await primaryCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task SlowPrimary_StillWinsIfBackupFails()
    {
        var r = await Hedge.RunAsync(async _ => { await Task.Delay(150); return 1; },
            _ => Task.FromException<int>(new InvalidOperationException("备用也挂了")), After, CancellationToken.None);
        Assert.Equal(1, r);
    }

    [Fact]
    public async Task FailedPrimary_RetriesEvenWhenParallelBackupIsOff()
    {
        var r = await Hedge.RunAsync(_ => Task.FromException<int>(new TimeoutException()), _ => Task.FromResult(2), TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(2, r);
    }

    [Fact]
    public async Task BothFail_Throws()
        => await Assert.ThrowsAsync<InvalidOperationException>(() => Hedge.RunAsync(
            _ => Task.FromException<int>(new TimeoutException()), _ => Task.FromException<int>(new InvalidOperationException()), After, CancellationToken.None));

    [Fact]
    public async Task Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hedge.RunAsync(
            async ct => { await Task.Delay(Timeout.Infinite, ct); return 1; },
            async ct => { await Task.Delay(Timeout.Infinite, ct); return 2; }, After, cts.Token));
    }

    // ---------- 播放队列 ----------

    private static (SpeechQueuePlayer P, Action<double> Advance) Player()
    {
        var t = new DateTime(2026, 1, 1);
        var p = new SpeechQueuePlayer(16000, 1, 16000) { SynchronousEvents = true, Clock = () => t };
        return (p, s => t = t.AddSeconds(s));
    }

    [Fact]
    public void HeadStuck_LaterReady_HeadIsSkipped()
    {
        var (p, advance) = Player();
        var head = p.Enqueue(1, 0, "卡住的这句");
        var next = p.Enqueue(2, 0);
        p.Append(next, Enumerable.Repeat(0.5f, 160).ToArray());
        p.Complete(next);

        var buf = new float[160];
        p.Read(buf, 0, 160);
        Assert.All(buf, v => Assert.Equal(0f, v)); // 还没到 3 秒：按顺序等
        advance(3.5);
        p.Read(buf, 0, 160);
        Assert.All(buf, v => Assert.Equal(0.5f, v));
        Assert.Equal("skipped", head.EndReason);
    }

    [Fact]
    public void HeadSlow_NothingElseReady_KeepsWaiting()
    {
        var (p, advance) = Player();
        var head = p.Enqueue(1, 0);
        p.Enqueue(2, 0);
        advance(5);
        p.Read(new float[160], 0, 160);
        Assert.False(head.Cancelled);
        Assert.Equal(2, p.PendingCount);
    }

    [Fact]
    public void HeadAlreadyPlaying_IsNeverSkipped()
    {
        var (p, advance) = Player();
        var head = p.Enqueue(1, 0);
        p.Append(head, Enumerable.Repeat(0.1f, 160).ToArray());
        var next = p.Enqueue(2, 0);
        p.Append(next, Enumerable.Repeat(0.5f, 160).ToArray());
        p.Read(new float[160], 0, 160); // 队首开始播
        advance(4);
        var buf = new float[160];
        p.Read(buf, 0, 160);
        Assert.False(head.Cancelled);
        Assert.All(buf, v => Assert.Equal(0f, v)); // 正在播的那句还没播完，后面的等着
    }
}

/// <summary>2026-11-24 实战里被当成语气词 / 半句话吞掉的句子。</summary>
public class ShortUtteranceTests
{
    private static readonly IReadOnlySet<string> Keep =
        TestTerms.Cod().SingleWordTerms(Direction.EnToZh);

    [Theory]
    [InlineData("What is it?", false)]
    [InlineData("You good?", false)]
    [InlineData("Contract.", false)]
    [InlineData("Chopper!", false)]
    [InlineData("What?", true)]
    [InlineData("Right?", true)]
    [InlineData("Yeah, yeah?", true)]
    [InlineData("Okay.", true)]
    [InlineData("prison", true)]
    [InlineData("Copy.", true)]
    public void Backchannel_KeepsQuestionsAndGameWords(string text, bool skip)
        => Assert.Equal(skip, TranslationChannel.IsBackchannel(text, Keep));

    [Theory]
    [InlineData("I got you.", false)]
    [InlineData("Hope so.", false)]
    [InlineData("I figure so.", false)]
    [InlineData("Come on.", false)]
    [InlineData("Hold on.", false)]
    [InlineData("I'm in.", false)]
    [InlineData("Got that.", false)]
    [InlineData("Look at this.", false)]
    [InlineData("I can.", false)]
    [InlineData("We've got the.", true)]
    [InlineData("Grab that and.", true)]
    [InlineData("It's a.", true)]
    [InlineData("not at.", true)]
    public void DanglingFragment_DoesNotSwallowCompletePhrases(string text, bool frag)
        => Assert.Equal(frag, TranslationChannel.IsDanglingFragment(text));
}

/// <summary>队友语音的语种核对：自动判断把英文认成中文 / 别的语言时，改用指定英文的识别结果。</summary>
public class ReceiveLanguageTests
{
    private sealed class Judge(bool english) : GVT.Core.Aliyun.ITranslator
    {
        public int Calls;
        public Task<GVT.Core.Aliyun.TranslationResult> TranslateAsync(string text, Direction d, IReadOnlyList<string> ctx, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SpokeEnglishAsync(string zh, string en, CancellationToken ct) { Calls++; return Task.FromResult(english); }
    }

    [Theory]
    [InlineData("Push left.", "en", "Push left.", "Push left.", "auto-en")]
    [InlineData("Em pux.", "fr", "Ambush.", "Ambush.", "other→en")]
    [InlineData("对。", "zh", "Three.", "Three.", "short→en")]
    [InlineData("去。", "zh", "Two.", "Two.", "short→en")]
    [InlineData("嗯。", "zh", "Hmm.", "嗯。", "keep:英文读法为空")]
    public async Task Rules(string auto, string lang, string en, string expected, string how)
    {
        var j = new Judge(false);
        var r = await TranslationChannel.ResolveReceiveLanguageAsync(auto, lang, en, j, CancellationToken.None);
        Assert.Equal(expected, r.Text);
        Assert.Equal(how, r.How);
        Assert.Equal(0, j.Calls);
    }

    [Theory]
    [InlineData(true, "Sinister was a bio weapon.")]
    [InlineData(false, "清除一些不良外甥。")]
    public async Task LongChinese_AsksTheJudge(bool english, string expected)
    {
        var j = new Judge(english);
        var r = await TranslationChannel.ResolveReceiveLanguageAsync("清除一些不良外甥。", "zh", "Sinister was a bio weapon.", j, CancellationToken.None);
        Assert.Equal(expected, r.Text);
        Assert.Equal(1, j.Calls);
    }

    [Fact]
    public void MeaningfulCjk_IgnoresFillers()
    {
        Assert.Equal(0, TranslationChannel.MeaningfulCjk("呃，嘿嘿嘿。"));
        Assert.Equal(1, TranslationChannel.MeaningfulCjk("对呀。"));
        Assert.Equal(7, TranslationChannel.MeaningfulCjk("我困了，我要睡觉。"));
    }

    /// <summary>指定英文的那一路也写出了汉字：就是中文，不用再问。</summary>
    [Fact]
    public async Task EnglishReadingInChinese_StaysChinese()
    {
        var j = new Judge(true);
        var r = await TranslationChannel.ResolveReceiveLanguageAsync("啊，外挂。", "zh", "Ah, 外挂.", j, CancellationToken.None);
        Assert.Equal("啊，外挂。", r.Text);
        Assert.Equal("keep:英文读法是中文", r.How);
        Assert.Equal(0, j.Calls);
    }

    /// <summary>实测对局里，说中文的队友常被指定英文那一路直接译成通顺的英文；记住他常说中文后照中文处理。</summary>
    [Theory]
    [InlineData("好听。", "How are you?")]
    [InlineData("能听到我说话吗？", "Can you hear me?")]
    public async Task SpeakerWhoUsuallySpeaksChinese_StaysChinese(string auto, string en)
    {
        var j = new Judge(true);
        var r = await TranslationChannel.ResolveReceiveLanguageAsync(auto, "zh", en, j, CancellationToken.None, usuallyOther: true);
        Assert.Equal(auto, r.Text);
        Assert.Equal("zh", r.Language);
        Assert.Equal(0, j.Calls);
    }

    [Fact]
    public async Task SpeakerWhoUsuallySpeaksChinese_OtherLanguagesStillUseEnglishReading()
    {
        var r = await TranslationChannel.ResolveReceiveLanguageAsync("Em pux.", "fr", "Ambush.", new Judge(false), CancellationToken.None, usuallyOther: true);
        Assert.Equal("Ambush.", r.Text);
    }

    [Fact]
    public void SpeakerLanguages_RemembersOnlyClearSentences()
    {
        var s = new GVT.Core.Speakers.SpeakerLanguages();
        s.Learn("A", "对。", "zh", "judge→zh");             // 太短，不算
        s.Learn("A", "能听到我说话吗？", "zh", "judge→zh");
        s.Learn("A", "你反正能听懂。", "zh", "keep:判断失败"); // 没判出来，不算
        Assert.False(s.SpeaksChinese("A"));
        s.Learn("A", "这才是真正的美国。", "zh", "judge→zh");
        Assert.True(s.SpeaksChinese("A"));
        Assert.False(s.SpeaksChinese("B"));
        Assert.False(s.SpeaksChinese(null));

        // 之后说的整句英文多起来，就不再当作说中文的人
        s.Learn("A", "Push left side.", "en", "auto-en");
        s.Learn("A", "Watch the roof.", "en", "auto-en");
        Assert.False(s.SpeaksChinese("A"));
    }
}
