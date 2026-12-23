using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>
/// 本局总结：停止翻译后弹出。本局统计、复盘、导出对话记录、AI 总结（点了才请求，按量计费）。
/// </summary>
public sealed partial class SessionViewModel : PageViewModel
{
    /// <summary>生成总结，返回文字和这次花的钱（元）。</summary>
    public delegate Task<(string Text, double CostYuan)> Summarizer(IReadOnlyList<TranscriptLine> lines, CancellationToken ct);

    private readonly Summarizer _summarize;
    private EndedSession? _ended;
    private List<TranscriptLine> _lines = new();
    private CancellationTokenSource? _cts;
    private double? _summaryCost;

    public SessionViewModel(AppServices services, Summarizer summarize) : base(services) => _summarize = summarize;

    /// <summary>点了“复盘这一局”。复盘窗口盖在本局总结上面，关掉后回到这里。</summary>
    public event Action<EndedSession>? ReviewRequested;

    [ObservableProperty] private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary), nameof(SummarizeText))]
    [NotifyCanExecuteChangedFor(nameof(CopySummaryCommand))]
    private string _summaryText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummarizeText))]
    [NotifyCanExecuteChangedFor(nameof(SummarizeCommand))]
    private bool _summarizing;

    [ObservableProperty] private string _summaryError = "";

    // ---------- 统计 ----------

    public string TimeText => _ended is { } e ? $"{e.Start:MM-dd HH:mm} – {e.End:HH:mm}" : "";
    public string DurationText => _ended is { } e ? SessionReport.DurationText(e.End - e.Start) : "";
    public string CostText => _ended is { } e ? "¥" + e.CostYuan.ToString("0.00") : "";
    public string MateCountText => _ended is { } e ? e.Report.Stats("接收").Total.ToString() : "";
    public string MeCountText => _ended is { } e ? e.Report.Stats("发送").Total.ToString() : "";
    /// <summary>播报 / 过滤 / 延迟 / 快查这些细项（和日志里的本局报告一样，去掉第一行）。</summary>
    public string DetailText => _ended is { } e ? string.Join("\n", Report(e).Split('\n').Skip(1)) : "";
    public bool HasSpeech => _ended?.HasSpeech == true;
    public bool HasLines => _lines.Count > 0;

    public bool HasSummary => SummaryText.Length > 0;
    public string SummarizeText => Summarizing ? T("生成中…") : HasSummary ? T("重新生成") : T("生成总结");
    public string SummaryNote => _summaryCost is { } c ? T("本次总结花费约 ¥{0}", c.ToString("0.000")) : T("用翻译模型生成，按量计费，费用很低");

    private static string Report(EndedSession e) => e.Report.Build(e.End, e.CostYuan, e.Flagged);

    /// <param name="speaker">这句是哪个队友（界面上的标注）。</param>
    public void Show(EndedSession ended, Func<string, long, string?> speaker)
    {
        var lines = new List<TranscriptLine>();
        try
        {
            if (File.Exists(ended.CsvPath)) lines = SessionTranscript.From(HistoryLog.Load(ended.CsvPath), speaker);
        }
        catch (Exception ex) { Log.Warn("读取本局记录失败：" + ex.Message); }
        Open(ended, lines);
    }

    /// <summary>截图检查（--shot）和测试用：直接给出记录。</summary>
    internal void Open(EndedSession ended, List<TranscriptLine> lines, string summary = "")
    {
        _cts?.Cancel();
        _cts = null;
        _ended = ended;
        _lines = lines;
        _summaryCost = null;
        Summarizing = false;
        SummaryError = "";
        SummaryText = summary;
        RefreshAll();
        IsOpen = true;
    }

    private void RefreshAll()
    {
        OnPropertyChanged(string.Empty); // 统计区的文字都是算出来的，一起刷新
        SummarizeCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
    }

    public override void RefreshLanguage() => OnPropertyChanged(string.Empty);

    [RelayCommand]
    public void Close()
    {
        _cts?.Cancel();
        IsOpen = false;
    }

    private bool CanSummarize() => HasLines && !Summarizing;

    [RelayCommand(CanExecute = nameof(CanSummarize))]
    private async Task Summarize()
    {
        var cts = _cts = new CancellationTokenSource();
        var lines = _lines;
        Summarizing = true;
        SummaryError = "";
        try
        {
            var (text, cost) = await _summarize(lines, cts.Token);
            if (cts.IsCancellationRequested) return; // 关掉了，或者已经换到下一局
            _summaryCost = cost;
            SummaryText = text;
            OnPropertyChanged(nameof(SummaryNote));
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            Log.Warn("生成本局总结失败：" + ex.Message);
            SummaryError = Describe(ex);
        }
        finally
        {
            if (_cts == cts) Summarizing = false;
        }

        static string Describe(Exception ex)
        {
            var kind = ServiceFailure.Classify(ex);
            return kind == FailureKind.Other ? T("生成失败：") + ex.Message : T("生成失败：") + ServiceFailure.Title(kind) + "\n" + ServiceFailure.Advice(kind);
        }
    }

    private bool CanCopySummary() => HasSummary;

    [RelayCommand(CanExecute = nameof(CanCopySummary))]
    private void CopySummary()
    {
        try { System.Windows.Clipboard.SetText(SummaryText); S.Shell.Toast(T("已复制")); }
        catch (Exception ex) { S.Shell.Toast(T("复制失败：") + ex.Message); }
    }

    [RelayCommand(CanExecute = nameof(HasLines))]
    private void Export()
    {
        if (_ended is not { } ended) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = T("导出对话记录（里面有你和队友说过的话，分享前请确认）"),
            Filter = T("文本文件 (*.txt)|*.txt|表格 (*.csv)|*.csv"),
            FileName = $"{T("游戏双译记录")}-{ended.Start:yyyyMMdd-HHmm}",
            AddExtension = true,
        };
        if (dlg.ShowDialog(S.Shell.Owner) != true) return;
        try
        {
            Write(dlg.FileName);
            S.Shell.Toast(T("已导出 {0}", Path.GetFileName(dlg.FileName)));
        }
        catch (Exception ex) { S.Shell.Toast(T("导出失败：") + ex.Message); }
    }

    /// <summary>按扩展名写成表格或文本。带 BOM：Excel 和记事本才能认出中文。</summary>
    internal void Write(string path)
    {
        if (_ended is not { } ended) return;
        var text = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? SessionTranscript.ToCsv(_lines)
            : SessionTranscript.ToText($"{TimeText}\n{Report(ended)}", _lines, SummaryText);
        File.WriteAllText(path, text, new UTF8Encoding(true));
    }

    [RelayCommand]
    private void Review()
    {
        if (_ended is { } e) ReviewRequested?.Invoke(e);
    }
}
