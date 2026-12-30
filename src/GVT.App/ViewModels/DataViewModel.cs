using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.App.ViewModels;

/// <summary>某一天花在各环节上的钱（元）。</summary>
public sealed record DayCost(string Day, double Asr, double Translate, double Speech);

/// <summary>某一局：说了多少句、平均延迟（秒；那一局没有译音的方向为 null）。</summary>
public sealed record SessionPoint(string Start, int Minutes, int Sent, int Received, double? SendLatency, double? RecvLatency);

/// <summary>数据页：最近 30 天的花费，最近 20 局的句数和延迟。都从本机已有的记录里算。</summary>
public sealed partial class DataViewModel(UsageLedger ledger, Func<string> logDirectory) : ObservableObject
{
    private int _run;

    [ObservableProperty] private IReadOnlyList<DayCost> _days = [];
    [ObservableProperty] private IReadOnlyList<SessionPoint> _sessions = [];
    [ObservableProperty] private bool _loading;
    /// <summary>读过一次之后才刷新（没打开过数据页就不读历史文件）。</summary>
    private bool _used;
    private bool _demo;

    /// <summary>截图检查（--shot --demo）：放一组示例数据，不读本机记录。</summary>
    internal void ShowDemo()
    {
        _demo = true;
        var random = new Random(7);
        double Cost(double scale, bool used) => used ? Math.Round(scale * (0.4 + random.NextDouble()), 3) : 0;
        Days = Enumerable.Range(0, 30).Select(i =>
        {
            bool used = i % 5 != 2;
            return new DayCost(DateTime.Today.AddDays(i - 29).ToString("MM-dd"), Cost(0.32, used), Cost(0.11, used), Cost(0.5, used));
        }).ToList();
        Sessions = Enumerable.Range(0, 20).Select(i => new SessionPoint(DateTime.Today.AddDays(i - 19).ToString("MM-dd") + " 21:00", 20 + random.Next(70),
            8 + random.Next(30), 20 + random.Next(60), Math.Round(1.1 + random.NextDouble() * 0.6, 2), Math.Round(1.5 + random.NextDouble() * 0.9, 2))).ToList();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_demo) return;
        _used = true;
        int run = ++_run;
        Days = ledger.RecentDays(30)
            .Select(d => new DayCost(d.Day.ToString("MM-dd"), Math.Round(d.Amount.Asr, 4), Math.Round(d.Amount.Translate, 4), Math.Round(d.Amount.Speech, 4)))
            .ToList();
        Loading = true;
        var dir = logDirectory();
        List<SessionPoint> points;
        try { points = await Task.Run(() => Read(dir)); }
        catch (Exception ex) { Log.Warn("读取历史数据失败：" + ex.Message); points = []; }
        if (run != _run) return;
        Sessions = points;
        Loading = false;
    }

    public void Refresh()
    {
        if (_used) _ = LoadAsync();
    }

    internal static List<SessionPoint> Read(string logDir)
    {
        var result = new List<SessionPoint>();
        foreach (var s in HistoryLog.ListSessions(logDir, 20))
        {
            List<HistoryRow> rows;
            try { rows = HistoryLog.Load(s.FilePath); }
            catch (IOException) { continue; }
            double? Average(string channel)
            {
                var values = rows.Where(r => r.Record.Channel == channel && r.Record.Outcome == "done" && r.Record.EndToPlayMs != null)
                    .Select(r => r.Record.EndToPlayMs!.Value).ToList();
                return values.Count == 0 ? null : Math.Round(values.Average() / 1000, 2);
            }
            result.Add(new SessionPoint(s.Start.ToString("MM-dd HH:mm"), Math.Max(0, (int)Math.Round((s.End - s.Start).TotalMinutes)),
                rows.Count(r => r.Record.Channel == "发送"), rows.Count(r => r.Record.Channel == "接收"), Average("发送"), Average("接收")));
        }
        result.Reverse(); // 从早到晚
        return result;
    }
}
