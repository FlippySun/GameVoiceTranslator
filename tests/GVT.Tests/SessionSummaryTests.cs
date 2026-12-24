using GVT.Core.Aliyun;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>本局总结：对话记录的整理、导出，以及交给模型的总结请求内容。</summary>
public class SessionSummaryTests
{
    private static HistoryRow Row(string channel, long id, string source, string translation, string outcome = "done")
        => new(new DateTime(2026, 12, 23, 21, 0, 0).AddSeconds(id),
            new LatencyRecord { Channel = channel, Id = id, Source = source, Translation = translation, Outcome = outcome });

    [Fact]
    public void Transcript_LabelsSpeakers_AndExplainsUnsentLines()
    {
        var lines = SessionTranscript.From(new[]
        {
            Row("接收", 1, "Two on the roof.", "楼顶有两个人。"),
            Row("发送", 2, "快走", "Let's go.", "cancelled"),
            Row("接收", 3, "yeah", "", "backchannel"),
        }, (_, id) => id == 1 ? "队友 A" : null);

        Assert.Equal(new[] { "队友 A", "我", "队友" }, lines.Select(l => l.Speaker));
        Assert.Equal("楼顶有两个人。", lines[0].Translation);
        Assert.Equal("", lines[0].Note);
        Assert.Equal(("", "已取消，未发出"), (lines[1].Translation, lines[1].Note)); // 没发出去的译文不算数
        Assert.Equal("语气词，未播报", lines[2].Note);

        var text = SessionTranscript.ToText("12-23 21:00 – 21:40", lines, "本局经过\n打赢了");
        Assert.Contains("[21:00:01] 队友 A：Two on the roof.", text);
        Assert.Contains("    → 楼顶有两个人。", text);
        Assert.Contains("【AI 总结】", text);
        Assert.Contains("（语气词，未播报）", text);
        Assert.DoesNotContain("【AI 总结】", SessionTranscript.ToText("x", lines));
    }

    [Fact]
    public void RawVoice_IsListedAsSentInMyOwnVoice()
    {
        var lines = SessionTranscript.From(new[] { Row("发送", 1, "你们先走", "", "raw"), Row("发送", 2, "", "", "raw") });
        Assert.Equal(("你们先走", "原声直发"), (lines[0].Source, lines[0].Note));
        Assert.Equal("原声 0.0 秒", lines[1].Source);

        var rep = new SessionReport(DateTime.Now);
        rep.Add(new LatencyRecord { Channel = "发送", Outcome = "done" });
        rep.Add(new LatencyRecord { Channel = "发送", Outcome = "raw" });
        Assert.Contains("我 2 句：发出 1 · 原声直发 1 句", rep.Build(DateTime.Now, 0, 0));
        Assert.Empty(rep.Stats("发送").Skipped);
    }

    /// <summary>没识别出文字的原声在历史记录里也要看得到。</summary>
    [Fact]
    public void History_KeepsRawVoiceWithoutText()
    {
        var dir = Directory.CreateTempSubdirectory("gvt-raw").FullName;
        try
        {
            var csv = new LatencyCsv(Path.Combine(dir, $"latency-{DateTime.Now:yyyyMMdd-HHmmss}.csv"));
            csv.Append(new LatencyRecord { Channel = "发送", Id = 1, Outcome = "raw", AudioSeconds = 2 });
            csv.Append(new LatencyRecord { Channel = "发送", Id = 2, Outcome = "empty" });
            var row = Assert.Single(HistoryLog.Load(csv.FilePath));
            Assert.Equal((1, "raw"), (row.Record.Id, row.Record.Outcome));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Csv_QuotesText_AndDefusesFormulas()
    {
        var csv = SessionTranscript.ToCsv(SessionTranscript.From(new[] { Row("接收", 1, "=HYPERLINK(\"x\")", "他说 \"快跑\", 然后") }));
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);
        Assert.Contains("\"他说 \"\"快跑\"\", 然后\"", csv);
        Assert.StartsWith("\"时间\",\"说话人\",\"原文\",\"译文\",\"备注\"", csv);
    }

    [Fact]
    public void SummaryRequest_UsesOnlyRealLines_AndKeepsTheLatestWhenTooLong()
    {
        var lines = SessionTranscript.From(new[]
        {
            Row("接收", 1, "Two on the roof.", "楼顶有两个人。"),
            Row("接收", 2, "yeah", "", "backchannel"),
            Row("发送", 3, "我绕后", "Flanking."),
        });
        var (system, user) = SessionSummarizer.BuildMessages(lines, "Call of Duty", "zh");
        Assert.Contains("Call of Duty", system);
        Assert.Contains("简体中文", system);
        Assert.Equal("21:00 队友: Two on the roof. => 楼顶有两个人。\n21:00 我: 我绕后 => Flanking.", user);
        Assert.Contains("plain English", SessionSummarizer.BuildMessages(lines, "Call of Duty", "en").System);

        // 全是语气词：总得有点内容给模型
        var fillers = SessionTranscript.From(new[] { Row("接收", 1, "yeah", "", "backchannel") });
        Assert.Contains("yeah", SessionSummarizer.BuildMessages(fillers, "x", "zh").User);

        var many = SessionTranscript.From(Enumerable.Range(1, 2000).Select(i => Row("接收", i, $"line {i} " + new string('a', 40), "")));
        var trimmed = SessionSummarizer.BuildMessages(many, "x", "zh").User;
        Assert.True(trimmed.Length <= SessionSummarizer.MaxTranscriptChars + 20);
        Assert.StartsWith("（前面部分从略）", trimmed);
        Assert.Contains("line 2000 ", trimmed);
        Assert.DoesNotContain("line 1 ", trimmed);
    }

    [Fact]
    public void SummaryRequest_IncludesLinesHeardInTheOriginalVoice()
    {
        var lines = SessionTranscript.From(new[]
        {
            Row("发送", 1, "快撤", "", "raw"),
            Row("发送", 2, "", "", "raw"), // 没识别出文字的原声没有内容可总结
            Row("接收", 3, "二楼有人", "", "original"),
            Row("接收", 4, "我去拿空投", "", "already-target"),
            Row("接收", 5, "Behind us.", "我们后面。"),
            Row("接收", 6, "yeah", "", "backchannel"),
        });
        var user = SessionSummarizer.BuildMessages(lines, "x", "zh").User;
        Assert.Equal("21:00 我: 快撤\n21:00 队友: 二楼有人\n21:00 队友: 我去拿空投\n21:00 队友: Behind us. => 我们后面。", user);
    }

    [Fact]
    public void SummaryText_DropsMarkdownMarks()
        => Assert.Equal("本局经过\n打得很凶", SessionSummarizer.Clean("## 本局经过\n**打得很凶**"));
}
