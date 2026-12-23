using System.IO;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.App.Services;

/// <summary>刚结束的一局：本局报告、延迟表、开始时间。</summary>
public sealed record EndedSession(SessionReport Report, string Text, string CsvPath, DateTime Start, DateTime End, string Session, double CostYuan, int Flagged)
{
    public bool HasSpeech => Report.Stats("接收").Total + Report.Stats("发送").Total > 0;
}

/// <summary>
/// 一局一局的记录：本局统计、每句的延迟记录（反馈里附上结果和耗时）、停止后留下的最近几句录音。
/// </summary>
public sealed class SessionRecords
{
    private readonly Dictionary<(string, string, long), LatencyRecord> _latency = new();
    private (string Session, Dictionary<(string Channel, long Id), float[]> Audio)? _lastAudio;

    /// <summary>正在进行（或刚结束）的这一局；还没开始过为 null。</summary>
    public SessionReport? Current { get; private set; }

    /// <summary>点开始时：新的一局。</summary>
    public string Begin()
    {
        Current = new SessionReport(DateTime.Now);
        return Current.Session;
    }

    public void Record(LatencyRecord r)
    {
        if (Current == null) return;
        Current.Add(r);
        _latency[(Current.Session, r.Channel, r.Id)] = r;
    }

    /// <summary>打开历史记录时，把那一局的延迟记录也放进来。</summary>
    public void Remember(string session, LatencyRecord r) => _latency[(session, r.Channel, r.Id)] = r;

    public LatencyRecord? Latency(string session, string channel, long id)
        => _latency.TryGetValue((session, channel, id), out var r) ? r : null;

    /// <summary>停止翻译时（引擎还没释放）：留下录音，算出本局结果。</summary>
    public EndedSession? End(Engine engine, Func<string, int> flaggedCount)
    {
        if (Current is not { } report) return null;
        _lastAudio = (report.Session, engine.RecentAudioSnapshot());
        var cost = engine.Usage.CostYuan;
        var flagged = flaggedCount(report.Session);
        var now = DateTime.Now;
        return new EndedSession(report, report.Build(now, cost, flagged), engine.LatencyCsvPath, report.Start, now, report.Session, cost, flagged);
    }

    /// <summary>这一句的录音：正在翻译的从引擎里拿，刚结束的从留下的里面拿。</summary>
    public float[]? Audio(Engine? engine, string session, string channel, long id)
    {
        if (engine != null && Current != null && session == Current.Session) return engine.RecentAudio(channel, id);
        return _lastAudio is { } last && last.Session == session && last.Audio.TryGetValue((channel, id), out var a) ? a : null;
    }
}
