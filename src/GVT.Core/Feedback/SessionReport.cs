using GVT.Core.Pipeline;

namespace GVT.Core.Feedback;

/// <summary>一局（点开始到停止）的统计：停止时在界面上弹出的本局报告。</summary>
public sealed class SessionReport
{
    private readonly object _lock = new();
    private readonly List<LatencyRecord> _records = new();

    public SessionReport(DateTime start) => Start = start;

    public DateTime Start { get; }
    public string Session => Start.ToString("yyyyMMdd-HHmmss");

    public void Add(LatencyRecord r) { lock (_lock) _records.Add(r); }

    /// <summary>跳过原因 → 给人看的说法。</summary>
    public static string OutcomeName(string outcome) => outcome switch
    {
        "backchannel" => "语气词",
        "already-target" => "说中文",
        "empty" or "garbled" or "empty-translation" => "没听清",
        "other-language" => "其他语言",
        "fragment" => "半句话",
        "echo" => "回声",
        "cancelled" or "通道已关闭" => "已取消",
        "stale" => "排队太久",
        "skipped" => "卡住跳过",
        "blocked" => "被平台拦截",
        "error" => "出错",
        _ => outcome,
    };

    public sealed record ChannelStats(int Total, int Done, IReadOnlyList<(string Reason, int Count)> Skipped, double? MedianMs);

    public ChannelStats Stats(string channel)
    {
        List<LatencyRecord> rs;
        lock (_lock) rs = _records.Where(r => r.Channel == channel).ToList();
        var done = rs.Where(r => r.Outcome == "done").ToList();
        var skipped = rs.Where(r => r.Outcome != "done")
            .GroupBy(r => OutcomeName(r.Outcome)).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
        var lat = done.Where(r => r.EndToPlayMs != null).Select(r => r.EndToPlayMs!.Value).OrderBy(x => x).ToList();
        return new ChannelStats(rs.Count, done.Count, skipped, lat.Count == 0 ? null : lat[lat.Count / 2]);
    }

    /// <summary>几行摘要文字。</summary>
    public string Build(DateTime end, double costYuan, int flagged)
    {
        var dur = end - Start;
        var durText = dur.TotalHours >= 1 ? $"{(int)dur.TotalHours} 小时 {dur.Minutes} 分" : dur.TotalMinutes >= 1 ? $"{(int)dur.TotalMinutes} 分钟" : $"{Math.Max(1, (int)dur.TotalSeconds)} 秒";
        var lines = new List<string> { $"翻译已停止 · 本局 {durText} · 花费 ¥{costYuan:0.00}" };
        var mate = Stats("接收");
        if (mate.Total > 0)
        {
            var s = $"队友 {mate.Total} 句：播报 {mate.Done}";
            if (mate.Total > mate.Done)
                s += $"，过滤 {mate.Total - mate.Done}（{string.Join(" / ", mate.Skipped.Take(3).Select(x => $"{x.Reason} {x.Count}"))}{(mate.Skipped.Count > 3 ? " / …" : "")}）";
            if (mate.MedianMs != null) s += $" · 中位延迟 {mate.MedianMs.Value / 1000:0.0} 秒";
            lines.Add(s);
        }
        var me = Stats("发送");
        if (me.Total > 0 || flagged > 0)
        {
            var s = $"我 {me.Total} 句：发出 {me.Done}";
            if (me.MedianMs != null) s += $" · 中位延迟 {me.MedianMs.Value / 1000:0.0} 秒";
            if (flagged > 0) s += $" · 标记问题 {flagged} 句";
            lines.Add(s);
        }
        if (mate.Total == 0 && me.Total == 0) lines.Add("这一局没有识别到说话");
        return string.Join("\n", lines);
    }
}
