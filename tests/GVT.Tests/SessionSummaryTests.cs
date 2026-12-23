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
        var (system, user) = SessionSummarizer.BuildMessages(lines, "Call of Duty", english: false);
        Assert.Contains("Call of Duty", system);
        Assert.Contains("简体中文", system);
        Assert.Equal("21:00 队友: Two on the roof. => 楼顶有两个人。\n21:00 我: 我绕后 => Flanking.", user);
        Assert.Contains("plain English", SessionSummarizer.BuildMessages(lines, "Call of Duty", english: true).System);

        // 全是语气词：总得有点内容给模型
        var fillers = SessionTranscript.From(new[] { Row("接收", 1, "yeah", "", "backchannel") });
        Assert.Contains("yeah", SessionSummarizer.BuildMessages(fillers, "x", false).User);

        var many = SessionTranscript.From(Enumerable.Range(1, 2000).Select(i => Row("接收", i, $"line {i} " + new string('a', 40), "")));
        var trimmed = SessionSummarizer.BuildMessages(many, "x", false).User;
        Assert.True(trimmed.Length <= SessionSummarizer.MaxTranscriptChars + 20);
        Assert.StartsWith("（前面部分从略）", trimmed);
        Assert.Contains("line 2000 ", trimmed);
        Assert.DoesNotContain("line 1 ", trimmed);
    }

    [Fact]
    public void SummaryText_DropsMarkdownMarks()
        => Assert.Equal("本局经过\n打得很凶", SessionSummarizer.Clean("## 本局经过\n**打得很凶**"));
}
