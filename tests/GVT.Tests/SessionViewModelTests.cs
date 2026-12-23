using GVT.App.Services;
using GVT.App.ViewModels;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>停止翻译后的本局总结窗口：统计、AI 总结的几种结果、导出。</summary>
public class SessionViewModelTests
{
    private sealed class Shell : IShell
    {
        public void Toast(string text) { }
        public System.Windows.Window Owner => null!;
        public bool EngineRunning => false;
        public void Navigate(string page) { }
    }

    private static SessionViewModel Create(SessionViewModel.Summarizer summarize)
        => new(new AppServices(new AppConfig(), new TermStore(AppConfig.ConfigDirectory), new Shell(), debounceSave: false), summarize);

    private static EndedSession Ended(string csvPath, bool speech = true)
    {
        var start = new DateTime(2026, 12, 23, 21, 0, 0);
        var report = new SessionReport(start);
        if (speech)
        {
            report.Add(new LatencyRecord { Channel = "接收", Outcome = "done", EndToPlayMs = 1200 });
            report.Add(new LatencyRecord { Channel = "接收", Outcome = "backchannel" });
            report.Add(new LatencyRecord { Channel = "发送", Outcome = "done", EndToPlayMs = 900 });
        }
        var end = start.AddMinutes(40);
        return new EndedSession(report, report.Build(end, 0.5, 1), csvPath, start, end, report.Session, 0.5, 1);
    }

    private static string Csv()
    {
        var path = Path.Combine(Path.GetTempPath(), $"latency-20261223-210000-{Guid.NewGuid():N}.csv");
        var csv = new LatencyCsv(path);
        csv.Append(new LatencyRecord { Channel = "接收", Id = 1, Source = "Two on the roof.", Translation = "楼顶有两个人。", Outcome = "done" });
        csv.Append(new LatencyRecord { Channel = "发送", Id = 2, Source = "我绕后", Translation = "Flanking.", Outcome = "done" });
        return path;
    }

    [Fact]
    public async Task Shows_stats_reads_the_record_and_generates_a_summary()
    {
        var csv = Csv();
        var asked = new List<TranscriptLine>();
        var vm = Create((lines, _) => { asked.AddRange(lines); return Task.FromResult(("打得很凶", 0.0012)); });
        try
        {
            vm.Show(Ended(csv), (_, id) => id == 1 ? "队友 A" : null);

            Assert.True(vm.IsOpen);
            Assert.Equal(("40 分钟", "¥0.50", "2", "1"), (vm.DurationText, vm.CostText, vm.MateCountText, vm.MeCountText));
            Assert.Contains("过滤 1", vm.DetailText);
            Assert.Contains("标记问题 1 句", vm.DetailText);
            Assert.DoesNotContain("翻译已停止", vm.DetailText); // 时长和花费在上面的大字里
            Assert.True(vm.HasLines);
            Assert.True(vm.SummarizeCommand.CanExecute(null));
            Assert.False(vm.CopySummaryCommand.CanExecute(null));

            await vm.SummarizeCommand.ExecuteAsync(null);

            Assert.Equal("打得很凶", vm.SummaryText);
            Assert.Equal(new[] { "队友 A", "我" }, asked.Select(l => l.Speaker));
            Assert.Equal("重新生成", vm.SummarizeText);
            Assert.Contains("¥0.001", vm.SummaryNote);
            Assert.True(vm.CopySummaryCommand.CanExecute(null));

            var txt = Path.ChangeExtension(csv, ".txt");
            var table = Path.ChangeExtension(csv, ".out.csv");
            vm.Write(txt);
            vm.Write(table);
            var text = File.ReadAllText(txt);
            Assert.Contains("打得很凶", text);
            Assert.Contains("[", text);
            Assert.Contains("翻译已停止", text);
            Assert.StartsWith("\"时间\"", File.ReadAllText(table));
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(table).Take(3));
            File.Delete(txt);
            File.Delete(table);
        }
        finally { File.Delete(csv); }
    }

    [Fact]
    public async Task Failed_summary_shows_why_and_can_retry()
    {
        var csv = Csv();
        var fail = true;
        var vm = Create((_, _) => fail ? throw new HttpRequestException("boom") : Task.FromResult(("好了", 0.0)));
        try
        {
            vm.Show(Ended(csv), (_, _) => null);
            await vm.SummarizeCommand.ExecuteAsync(null);
            Assert.Contains("连不上阿里云百炼", vm.SummaryError);
            Assert.False(vm.Summarizing);
            Assert.True(vm.SummarizeCommand.CanExecute(null));

            fail = false;
            await vm.SummarizeCommand.ExecuteAsync(null);
            Assert.Equal(("好了", ""), (vm.SummaryText, vm.SummaryError));
        }
        finally { File.Delete(csv); }
    }

    /// <summary>生成到一半关掉（或开始了下一局）：结果丢掉，请求取消。</summary>
    [Fact]
    public async Task Closing_cancels_the_running_summary()
    {
        var csv = Csv();
        var answer = new TaskCompletionSource<(string, double)>();
        CancellationToken token = default;
        var vm = Create((_, ct) => { token = ct; return answer.Task; });
        try
        {
            vm.Show(Ended(csv), (_, _) => null);
            var running = vm.SummarizeCommand.ExecuteAsync(null);
            Assert.True(vm.Summarizing);
            Assert.False(vm.SummarizeCommand.CanExecute(null));

            vm.Close();
            Assert.True(token.IsCancellationRequested);
            answer.SetResult(("迟到的总结", 0));
            await running;

            Assert.False(vm.IsOpen);
            Assert.Equal("", vm.SummaryText);
            vm.Show(Ended(csv), (_, _) => null);
            Assert.False(vm.Summarizing);
            Assert.True(vm.SummarizeCommand.CanExecute(null));
        }
        finally { File.Delete(csv); }
    }

    [Fact]
    public void Session_without_speech_has_no_record_actions()
    {
        var vm = Create((_, _) => Task.FromResult(("", 0.0)));
        vm.Show(Ended("", speech: false), (_, _) => null);
        Assert.False(vm.HasSpeech);
        Assert.False(vm.HasLines);
        Assert.False(vm.SummarizeCommand.CanExecute(null));
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.Contains("这一局没有识别到说话", vm.DetailText);
    }
}
