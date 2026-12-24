using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Feedback;

/// <summary>一局（点开始到停止）的统计：停止时在界面上弹出的本局总结。</summary>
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
        "backchannel" => T("语气词"),
        "already-target" => T("无需翻译"),
        "original" => T("只记录原声"),
        "empty" or "garbled" or "empty-translation" => T("没听清"),
        "other-language" => T("其他语言"),
        "fragment" => T("半句话"),
        "echo" => T("回声"),
        "cancelled" or "通道已关闭" => T("已取消"),
        "stale" => T("排队太久"),
        "skipped" => T("卡住跳过"),
        "blocked" => T("被平台拦截"),
        "error" => T("出错"),
        "raw" => T("原声直发"),
        _ => outcome,
    };

    /// <param name="SpecHits">推测翻译用上了几句。</param>
    /// <param name="SpecTried">推测过几句（用上 + 没用上）。</param>
    /// <param name="SpecCalls">推测一共多发了几次翻译。</param>
    /// <param name="Quick">快查（不调用翻译模型）几句。</param>
    public sealed record ChannelStats(int Total, int Done, IReadOnlyList<(string Reason, int Count)> Skipped, double? MedianMs,
        int SpecHits = 0, int SpecTried = 0, int SpecCalls = 0, int Quick = 0, int Raw = 0, int Original = 0);

    public ChannelStats Stats(string channel)
    {
        List<LatencyRecord> rs;
        lock (_lock) rs = _records.Where(r => r.Channel == channel).ToList();
        var done = rs.Where(r => r.Outcome == "done").ToList();
        var skipped = rs.Where(r => r.Outcome is not ("done" or "raw" or "original"))
            .GroupBy(r => OutcomeName(r.Outcome)).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
        var lat = done.Where(r => r.EndToPlayMs != null).Select(r => r.EndToPlayMs!.Value).OrderBy(x => x).ToList();
        return new ChannelStats(rs.Count, done.Count, skipped, lat.Count == 0 ? null : lat[lat.Count / 2],
            SpecHits: rs.Count(r => r.Speculation == "hit"),
            SpecTried: rs.Count(r => r.Speculation is "hit" or "miss"),
            SpecCalls: rs.Sum(r => r.Speculations),
            Quick: done.Count(r => r.Quick != ""),
            Raw: rs.Count(r => r.Outcome == "raw"),
            Original: rs.Count(r => r.Outcome == "original"));
    }

    public static string DurationText(TimeSpan dur)
        => dur.TotalHours >= 1 ? T("{0} 小时 {1} 分", (int)dur.TotalHours, dur.Minutes) : dur.TotalMinutes >= 1 ? T("{0} 分钟", (int)dur.TotalMinutes) : T("{0} 秒", Math.Max(1, (int)dur.TotalSeconds));

    /// <summary>几行摘要文字。第一行是时长和花费。</summary>
    public string Build(DateTime end, double costYuan, int flagged)
    {
        var lines = new List<string> { T("翻译已停止 · 本局 {0} · 花费 ¥{1}", DurationText(end - Start), costYuan.ToString("0.00")) };
        var mate = Stats("接收");
        if (mate.Total > 0)
        {
            var s = T("队友 {0} 句：播报 {1}", mate.Total, mate.Done);
            if (mate.Original > 0) s += " · " + T("只记录原声 {0} 句", mate.Original);
            int filtered = mate.Total - mate.Done - mate.Original;
            if (filtered > 0)
                s += T("，过滤 {0}（{1}）", filtered, string.Join(" / ", mate.Skipped.Take(3).Select(x => $"{x.Reason} {x.Count}")) + (mate.Skipped.Count > 3 ? " / …" : ""));
            if (mate.MedianMs != null) s += " · " + T("中位延迟 {0} 秒", (mate.MedianMs.Value / 1000).ToString("0.0"));
            lines.Add(s);
            var fast = new List<string>();
            if (mate.SpecTried > 0) fast.Add(T("提前翻译用上 {0}/{1} 句", mate.SpecHits, mate.SpecTried));
            if (mate.Quick > 0) fast.Add(T("快查 {0} 句", mate.Quick));
            if (fast.Count > 0) lines.Add(string.Join(" · ", fast));
        }
        var me = Stats("发送");
        if (me.Total > 0 || flagged > 0)
        {
            var s = T("我 {0} 句：发出 {1}", me.Total, me.Done);
            if (me.Raw > 0) s += " · " + T("原声直发 {0} 句", me.Raw);
            if (me.MedianMs != null) s += " · " + T("中位延迟 {0} 秒", (me.MedianMs.Value / 1000).ToString("0.0"));
            if (flagged > 0) s += " · " + T("标记问题 {0} 句", flagged);
            lines.Add(s);
        }
        if (mate.Total == 0 && me.Total == 0) lines.Add(T("这一局没有识别到说话"));
        return string.Join("\n", lines);
    }
}
