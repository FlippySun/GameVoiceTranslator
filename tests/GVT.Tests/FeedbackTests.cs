using System.IO.Compression;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.Tests;

public class FeedbackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-fb-" + Guid.NewGuid().ToString("N"));

    public FeedbackTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static FeedbackRecord Rec(long id, string ch = "接收", string src = "I have an incredible cardinal.", string session = "20261204-200000") => new()
    {
        Session = session, Time = new DateTime(2026, 12, 4, 20, 0, 0).AddSeconds(id), Channel = ch, Id = id, Source = src,
        Translation = "我有一把超棒的枢机主教。", Types = { FeedbackTypes.Mistranslated },
    };

    [Fact]
    public void Save_OverwritesSameSentence_AndKeepsOthers()
    {
        var s = new FeedbackStore(_dir);
        s.Save(Rec(1));
        s.Save(Rec(2));
        var again = Rec(1);
        again.Note = "改了";
        s.Save(again);
        var all = s.LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal("改了", s.Find("20261204-200000", "接收", 1)!.Note);
        // 不同局里编号相同的句子是两条
        s.Save(Rec(1, session: "20261205-100000"));
        Assert.Equal(3, s.LoadAll().Count);
        s.Remove(again);
        Assert.Null(s.Find("20261204-200000", "接收", 1));
    }

    [Fact]
    public void Save_WritesAudio()
    {
        var s = new FeedbackStore(_dir);
        var r = Rec(5);
        s.Save(r, new float[16000]);
        Assert.False(string.IsNullOrEmpty(r.AudioFile));
        Assert.True(File.Exists(Path.Combine(s.AudioDirectory, r.AudioFile)));
    }

    [Fact]
    public void RebuildCorpus_ThreeKinds_AndDeduplicates()
    {
        var s = new FeedbackStore(_dir);
        // 1) 术语改正 → 关键词
        var a = Rec(1);
        a.TermWord = "encodable card";
        a.TermTarget = "可编码钥匙卡";
        s.Save(a);
        // 同一句原文在另一局又反馈了一次：只保留一行
        var a2 = Rec(9, session: "20261205-100000");
        a2.TermTarget = "可编码钥匙卡";
        s.Save(a2);
        // 2) 只有正确译文 → 第二列留空、第三列是参考译文
        var b = Rec(2, src: "So no one needs sanctioned.");
        b.ExpectedTranslation = "所以没人需要授权暗杀名单。";
        s.Save(b);
        // 3) 听错了 + 正确原话 + 录音 → 识别回放样本
        var c = Rec(3, src: "Right, patriot XML.");
        c.Types = new() { FeedbackTypes.Misheard };
        c.ExpectedSource = "Right, Patriot XMR.";
        s.Save(c, new float[8000]);
        // 我说的、什么都没填：不进语料
        s.Save(Rec(4, ch: "发送", src: "左边二楼"));

        var r = s.RebuildCorpus();
        Assert.Equal(1, r.Translation);
        Assert.Equal(1, r.Manual);
        Assert.Equal(1, r.Asr);
        var en2zh = File.ReadAllLines(Path.Combine(s.CorpusDirectory, "en2zh.tsv")).Where(l => !l.StartsWith('#')).ToList();
        Assert.Equal(2, en2zh.Count);
        Assert.Contains("I have an incredible cardinal.\t可编码钥匙卡\t", en2zh);
        Assert.Contains("So no one needs sanctioned.\t\t所以没人需要授权暗杀名单。", en2zh);
        Assert.Empty(File.ReadAllLines(Path.Combine(s.CorpusDirectory, "zh2en.tsv")).Where(l => !l.StartsWith('#')));
        Assert.Equal("Right, Patriot XMR.", File.ReadAllText(Path.Combine(s.CorpusDirectory, "asr-en", "001.txt")));
        Assert.True(File.Exists(Path.Combine(s.CorpusDirectory, "asr-en", "001.wav")));

        // 再生成一次结果一样（幂等）
        Assert.Equal(r, s.RebuildCorpus());
    }

    [Fact]
    public void ExportPackage_NeverIncludesKey_AndAudioOnlyWhenAsked()
    {
        var cfgDir = Path.Combine(_dir, "cfg");
        var logs = Path.Combine(cfgDir, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(cfgDir, "dashscope.key"), "secret");
        File.WriteAllText(Path.Combine(cfgDir, "my-terms.json"), "{}");
        File.WriteAllText(Path.Combine(cfgDir, "config.json"), "{\"Send\":{\"MicDevice\":\"张三的麦克风\"}}");
        File.WriteAllText(Path.Combine(logs, "app-20261204-195959.log"), "log");
        File.WriteAllText(Path.Combine(logs, "app-20261101-100000.log"), "old");
        var s = new FeedbackStore(cfgDir);
        s.Save(Rec(1), new float[1600]);

        var zip = Path.Combine(_dir, "a.zip");
        s.ExportPackage(zip, includeAudio: false, cfgDir, "1.0.3");
        using (var z = ZipFile.OpenRead(zip))
        {
            var names = z.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("feedback.jsonl", names);
            Assert.Contains("my-terms.json", names);
            Assert.Contains("logs/app-20261204-195959.log", names);
            Assert.DoesNotContain("logs/app-20261101-100000.log", names);  // 没有反馈的日子不导出
            Assert.DoesNotContain(names, n => n.Contains("key", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, n => n.StartsWith("audio/"));
            using var cfg = new StreamReader(z.GetEntry("config.json")!.Open());
            Assert.DoesNotContain("张三", cfg.ReadToEnd());
        }
        s.ExportPackage(zip, includeAudio: true, cfgDir, "1.0.3");
        using (var z = ZipFile.OpenRead(zip))
            Assert.Contains(z.Entries, e => e.FullName.StartsWith("audio/"));
    }

    [Fact]
    public void SessionReport_SummarizesBothDirections()
    {
        var start = new DateTime(2026, 12, 4, 20, 0, 0);
        var rep = new SessionReport(start);
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "done", EndToPlayMs = 1000 });
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "done", EndToPlayMs = 1400 });
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "done", EndToPlayMs = 1200 });
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "backchannel" });
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "backchannel" });
        rep.Add(new LatencyRecord { Channel = "接收", Outcome = "already-target" });
        rep.Add(new LatencyRecord { Channel = "发送", Outcome = "done", EndToPlayMs = 900 });
        var text = rep.Build(start.AddMinutes(83), 1.844, 2);
        Assert.Contains("1 小时 23 分", text);
        Assert.Contains("¥1.84", text);
        Assert.Contains("队友 6 句：播报 3，过滤 3（语气词 2 / 无需翻译 1）", text);
        Assert.Contains("中位延迟 1.2 秒", text);
        Assert.Contains("我 1 句：发出 1", text);
        Assert.Contains("标记问题 2 句", text);
        Assert.Equal("20261204-200000", rep.Session);
    }

    [Fact]
    public void SessionReport_Empty()
        => Assert.Contains("没有识别到说话", new SessionReport(DateTime.Now).Build(DateTime.Now, 0, 0));

    [Fact]
    public void History_LoadsRows_QuotesCommasAndMidnight()
    {
        var path = Path.Combine(_dir, "latency-20261206-235900.csv");
        File.WriteAllText(path, LatencyRecord.CsvHeader + "\n" +
            "23:59:10.000,发送,1,1.21,133,514,814,822,done,\"你好，兄弟\",\"Hey, \"\"bro\"\"\"\n" +
            "23:59:20.000,发送,2,0.27,457,,,,empty,\"\",\"\"\n" +
            "00:00:05.500,接收,1,0.80,300,,,,backchannel,\"Yeah.\",\"\"\n", new System.Text.UTF8Encoding(true));

        var rows = HistoryLog.Load(path);
        Assert.Equal(2, rows.Count); // 空的那句不要
        Assert.Equal("你好，兄弟", rows[0].Record.Source);
        Assert.Equal("Hey, \"bro\"", rows[0].Record.Translation);
        Assert.Equal(822, rows[0].Record.EndToPlayMs);
        Assert.Equal(new DateTime(2026, 12, 6, 23, 59, 10), rows[0].Time);
        Assert.Equal(new DateTime(2026, 12, 7, 0, 0, 5, 500), rows[1].Time);
        Assert.Equal("backchannel", rows[1].Record.Outcome);

        var s = Assert.Single(HistoryLog.ListSessions(_dir));
        Assert.Equal("20261206-235900", s.Session);
        Assert.Equal((2, 1), (s.Total, s.Done));
    }

    [Fact]
    public void History_FindsRecordingOfTheSameSession()
    {
        var utt = Path.Combine(_dir, "utterances");
        Directory.CreateDirectory(utt);
        // 同一天两局，编号都从 1 开始
        foreach (var n in new[] { "20261206-101000-send-1", "20261206-114643-send-1", "20261206-114650-recv-1", "20261206-114700-send-11" })
            File.WriteAllBytes(Path.Combine(utt, n + ".wav"), []);
        var start = new DateTime(2026, 12, 6, 11, 46, 39);
        var send1 = HistoryLog.FindRecording(utt, start, "发送", 1, new DateTime(2026, 12, 6, 11, 46, 44));
        Assert.EndsWith("20261206-114643-send-1.wav", send1);
        Assert.EndsWith("20261206-114650-recv-1.wav", HistoryLog.FindRecording(utt, start, "接收", 1, new DateTime(2026, 12, 6, 11, 46, 51)));
        Assert.Null(HistoryLog.FindRecording(utt, start, "发送", 2, new DateTime(2026, 12, 6, 11, 47, 0)));
    }
}
