using System.Text;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Feedback;

/// <summary>一局对话里的一句（本局总结里导出、给 AI 总结用）。Note 非空 = 这句没翻译播报 / 没发出，写着原因。</summary>
/// <param name="InTalk">对方实际听到了这句（译音或原声）且有文字：给 AI 总结用。原声直发、只记录原声、无需翻译的句子虽然带备注，也算对话内容。</param>
public sealed record TranscriptLine(DateTime Time, bool IsMe, string Speaker, string Source, string Translation, string Note, bool InTalk = true);

/// <summary>把一局的延迟表整理成对话记录，并导出成文本或表格。</summary>
public static class SessionTranscript
{
    /// <param name="speaker">这句是哪个队友（界面上的标注）；没有返回 null。</param>
    public static List<TranscriptLine> From(IEnumerable<HistoryRow> rows, Func<string, long, string?>? speaker = null)
        => rows.Select(row =>
        {
            var r = row.Record;
            bool me = r.Channel == "发送", done = r.Outcome == "done";
            var who = me ? T("我") : speaker?.Invoke(r.Channel, r.Id) ?? T("队友");
            bool raw = r.Outcome is "raw" or "original"; // 原声直发 / 设置里不翻译：没有译文，也不算跳过
            var note = done ? "" : raw ? SessionReport.OutcomeName(r.Outcome)
                : me ? T("{0}，未发出", SessionReport.OutcomeName(r.Outcome)) : T("{0}，未播报", SessionReport.OutcomeName(r.Outcome));
            var source = r.Outcome == "raw" && r.Source.Trim().Length == 0 ? T("原声 {0} 秒", r.AudioSeconds.ToString("0.0")) : r.Source.Trim();
            bool inTalk = done || (raw || r.Outcome == "already-target") && r.Source.Trim().Length > 0;
            return new TranscriptLine(row.Time, me, who, source, done ? r.Translation.Trim() : "", note, inTalk);
        }).ToList();

    /// <param name="header">记录开头的几行（时间、花费、句数）。</param>
    /// <param name="summary">生成过 AI 总结就一起带上。</param>
    public static string ToText(string header, IReadOnlyList<TranscriptLine> lines, string? summary = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(T("游戏双译 · 本局记录")).AppendLine(Lines(header));
        if (!string.IsNullOrWhiteSpace(summary)) sb.AppendLine().AppendLine(T("【AI 总结】")).AppendLine(Lines(summary.Trim()));
        sb.AppendLine().AppendLine(T("【对话记录】"));
        foreach (var l in lines)
        {
            sb.Append('[').Append(l.Time.ToString("HH:mm:ss")).Append("] ").Append(T("{0}：", l.Speaker)).Append(l.Source);
            if (l.Note.Length > 0) sb.Append(T("（{0}）", l.Note));
            sb.AppendLine();
            if (l.Translation.Length > 0) sb.Append("    → ").AppendLine(l.Translation);
        }
        return sb.ToString();

        static string Lines(string text) => text.ReplaceLineEndings();
    }

    public static string ToCsv(IReadOnlyList<TranscriptLine> lines)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', new[] { T("时间"), T("说话人"), T("原文"), T("译文"), T("备注") }.Select(Quote)));
        foreach (var l in lines)
            sb.AppendLine(string.Join(',', new[] { l.Time.ToString("yyyy-MM-dd HH:mm:ss"), l.Speaker, l.Source, l.Translation, l.Note }.Select(Quote)));
        return sb.ToString();

        // 表格软件会把 = + - @ 开头的格子当公式算（队友说的话不该被执行）：前面加个撇号
        static string Quote(string s)
        {
            if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
