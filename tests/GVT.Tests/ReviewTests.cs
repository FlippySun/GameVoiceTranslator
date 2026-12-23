using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>赛后复盘：挑可疑的句子、统计反复听错的词、保存判定。</summary>
public class ReviewTests
{
    private static ReviewClip Clip(long id, string text, string outcome = "done", string channel = "接收")
        => new("20260101-200000", channel, id, new DateTime(2026, 1, 1, 20, 0, (int)id), text, "", outcome, $@"C:\x\{id}.wav", 2);

    [Theory]
    [InlineData("Two on the left.", "two on the left", 0)]
    [InlineData("I'm going to the head shot.", "I'm going to the headshot.", 0)]
    [InlineData("okay, two left", "OK. 2 left", 0)]
    [InlineData("左边有两个人", "左边有两个人。", 0)]
    [InlineData("", "", 0)]
    [InlineData("", "hello", 1)]
    public void Difference_IgnoresCaseAndPunctuation(string a, string b, double expected)
        => Assert.Equal(expected, SessionReview.Difference(a, b), 3);

    [Fact]
    public void Pick_OrdersByDifference_AndKeepsMarked()
    {
        var clips = new[]
        {
            Clip(1, "Two on the left, second floor."),          // 一样
            Clip(2, "He's in the red building."),                // 差一个词
            Clip(3, "Rotate to the gas station now."),           // 差很多
            Clip(4, "I got one."),                               // 一样，但游戏里标过
            Clip(5, "Yeah, yeah."),                              // 两边都是语气词
            Clip(6, "um", "garbled"),                            // 当时没听清，重听听出来了
        };
        var offline = new Dictionary<string, string>
        {
            [clips[0].AudioPath] = "Two on the left, second floor.",
            [clips[1].AudioPath] = "He's in the shed building.",
            [clips[2].AudioPath] = "Road tape to Vegas nation now.",
            [clips[3].AudioPath] = "I got one.",
            [clips[4].AudioPath] = "Yeah, okay.",
            [clips[5].AudioPath] = "Push the hospital.",
        };
        var picked = SessionReview.Pick(clips, offline, c => c.Id == 4);
        Assert.Equal(new long[] { 4, 6, 3, 2 }, picked.Select(p => p.Clip.Id));
        Assert.True(picked[0].Marked);
    }

    [Fact]
    public void Pick_LimitsToMax_ButNeverDropsMarked()
    {
        var clips = Enumerable.Range(1, 30).Select(i => Clip(i, "go to the bridge")).ToArray();
        var offline = clips.ToDictionary(c => c.AudioPath, _ => "go to the fridge");
        Assert.Equal(10, SessionReview.Pick(clips, offline, _ => false).Count);
        var marked = SessionReview.Pick(clips, offline, c => c.Id > 18);
        Assert.Equal(12, marked.Count);
        Assert.All(marked, p => Assert.True(p.Marked));
    }

    [Fact]
    public void RecurringWords_NeedsTwoSentences_AndSkipsKnownAndCommonWords()
    {
        var corrections = new[]
        {
            ("Go to the riverside market.", "Go to the Quillon market."),
            ("He is near quill on.", "He is near Quillon."),
            ("Watch the sniper.", "Watch the Vandal sniper."),
            ("快去老地方", "快去奎龙地铁站"),
            ("我在老地方等你", "我在奎龙地铁站等你"),
        };
        var words = SessionReview.RecurringWords(corrections, w => w.Equals("Vandal", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(words, w => w.Word == "Quillon" && w.Count == 2);
        Assert.Contains(words, w => w.Word == "奎龙地铁站" && w.Count == 2);
        Assert.DoesNotContain(words, w => w.Word.Equals("Vandal", StringComparison.OrdinalIgnoreCase));
        // 只出现一次的不列
        Assert.DoesNotContain(words, w => w.Count < 2);
    }

    [Fact]
    public void ReviewStore_KeepsLastVerdictPerRecording()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gvt-review-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ReviewStore(dir);
            store.Save(new ReviewMark { File = "a.wav", Verdict = ReviewVerdict.Right, Reference = "one" });
            store.Save(new ReviewMark { File = "b.wav", Verdict = ReviewVerdict.Unclear });
            store.Save(new ReviewMark { File = "a.wav", Verdict = ReviewVerdict.Wrong, Reference = "two" });
            var all = store.LoadAll();
            Assert.Equal(2, all.Count);
            Assert.Equal(ReviewVerdict.Wrong, all["a.wav"].Verdict);
            Assert.Equal("two", all["a.wav"].Reference);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Sample_SkipsBackchannelChineseAndReviewed()
    {
        var logs = Path.Combine(Path.GetTempPath(), "gvt-sample-" + Guid.NewGuid().ToString("N"));
        var audio = Path.Combine(logs, "utterances");
        Directory.CreateDirectory(audio);
        try
        {
            File.WriteAllText(Path.Combine(logs, "latency-20260101-200000.csv"), "header");
            void Add(string name, string text, double seconds)
            {
                File.WriteAllBytes(Path.Combine(audio, name + ".wav"), new byte[46 + (int)(seconds * 32000)]);
                File.WriteAllText(Path.Combine(audio, name + ".txt"), text);
            }
            Add("20260101-200100-recv-1", "Two on the left.", 2);
            Add("20260101-200101-recv-2", "Yeah.", 1);
            Add("20260101-200102-recv-3", "兄弟我在B点", 2);
            Add("20260101-200103-recv-4", "Too short", 0.3);
            Add("20260101-200104-send-5", "左边两个人", 2);
            Add("20260101-200105-recv-6", "Push the bridge now.", 2);
            var clips = SessionReview.Sample(logs, 10, new Random(1), new HashSet<string> { "20260101-200105-recv-6.wav" });
            var clip = Assert.Single(clips);
            Assert.Equal(1, clip.Id);
            Assert.Equal("20260101-200000", clip.Session);
            Assert.Equal(2, clip.Seconds, 2);
        }
        finally { Directory.Delete(logs, true); }
    }

    /// <summary>识别接口每分钟有次数限制：超了开头那一批就要排队；被限流的等一会儿重试，不丢句子。</summary>
    [Fact]
    public async Task Recognize_PacesAndRetriesWhenThrottled()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gvt-pace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var clips = Enumerable.Range(1, 3).Select(i =>
            {
                var path = Path.Combine(dir, $"20260101-200100-recv-{i}.wav");
                using (var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(16000, 16, 1)))
                    w.Write(new byte[32000], 0, 32000);
                return new ReviewClip("s", "接收", i, DateTime.Now, "hi", "", "", path, 1);
            }).ToList();
            var waits = new List<TimeSpan>();
            int calls = 0;
            var results = await SessionReview.RecognizeAsync(clips, (_, _, _) =>
                    ++calls == 1 ? throw new GVT.Core.Aliyun.DashScopeException("识别失败 429: busy") : Task.FromResult("ok"),
                null, CancellationToken.None, parallel: 1, perMinute: 3,
                delay: (t, _) => { waits.Add(t); return Task.CompletedTask; });
            Assert.Equal(3, results.Count);
            Assert.Equal(4, calls);
            Assert.Contains(TimeSpan.FromSeconds(3), waits); // 被限流后的等待
            Assert.Contains(waits, t => t > TimeSpan.FromSeconds(15)); // 每分钟 3 次，后面的要排队
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>离线一个词都没听到（一段杂音）：按空结果参与挑选，排在后面；整批都是杂音也不当成失败。</summary>
    [Fact]
    public async Task Recognize_NoWordsIsAnEmptyResult()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gvt-nowords-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "20260101-200100-recv-1.wav");
            using (var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(16000, 16, 1)))
                w.Write(new byte[32000], 0, 32000);
            var clip = new ReviewClip("s", "接收", 1, DateTime.Now, "Yeah, go.", "", "done", path, 1);
            var results = await SessionReview.RecognizeAsync(new[] { clip }, (_, _, _) =>
                    Task.FromException<string>(new GVT.Core.Aliyun.DashScopeException("识别失败 400: {\"code\":\"CLIENT_ERROR\",\"message\":\"ASR_RESPONSE_HAVE_NO_WORDS\"}")),
                null, CancellationToken.None);
            Assert.Equal("", results[path]);
            var pick = Assert.Single(SessionReview.Pick(new[] { clip }, results, _ => false));
            Assert.True(pick.Score <= 0.4);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FlagKey_StaysUnboundWhenAlreadyUsed()
    {
        var h = new HotkeyConfig { ReplayLast = "F5" };
        h.ResolveNewDefaults();
        Assert.Equal("", h.FlagLast);
        var d = new HotkeyConfig();
        d.ResolveNewDefaults();
        Assert.Equal("F5", d.FlagLast);
    }
}
