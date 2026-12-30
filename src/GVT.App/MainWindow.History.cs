using System.IO;
using CommunityToolkit.Mvvm.Input;
using GVT.App.ViewModels;
using GVT.App.Models;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>历史记录：把以前某一局的翻译记录重新放进对话里，逐句反馈、改正术语。</summary>
public partial class MainWindow
{
    private void OpenHistory()
    {
        if (_host.Running) { Toast(T("请先停止翻译，再打开历史记录")); return; }
        List<HistorySession> sessions;
        try { sessions = HistoryLog.ListSessions(Log.LogDirectory); }
        catch (Exception ex) { Toast(T("读取历史记录失败：") + ex.Message); return; }

        var h = _shell.History;
        h.CancelCommand ??= new RelayCommand(() => h.IsOpen = false);
        h.SampleCommand ??= new RelayCommand(ReviewSample);
        h.Sessions = sessions.Select(s => new HistoryItem
        {
            Time = $"{s.Start:yyyy-MM-dd}  {s.Start:HH:mm} – {s.End:HH:mm}",
            Count = T("{0} 句（翻译 {1} 句）", s.Total, s.Done),
            OpenCommand = new RelayCommand(() => PickHistory(s)),
            ReviewCommand = new RelayCommand(() => ReviewHistory(s)),
        }).ToList();
        h.IsOpen = true;
    }

    private void PickHistory(HistorySession s)
    {
        _shell.History.IsOpen = false;
        if (_host.Running) return;
        try { LoadHistory(s); }
        catch (Exception ex) { Toast(T("读取历史记录失败：") + ex.Message); }
    }

    private void LoadHistory(HistorySession s)
    {
        var rows = HistoryLog.Load(s.FilePath);
        var feedback = _feedback.LoadAll();
        var session = FeedbackSession(s, feedback);
        var flagged = feedback.Where(f => f.Session == session).Select(f => (f.Channel, f.Id)).ToHashSet();

        var recordings = new HistoryLog.RecordingIndex(UtteranceDir);
        var items = new List<TimelineItem>(rows.Count);
        foreach (var (time, r) in rows)
        {
            var item = new TimelineItem(r.Channel, r.Id)
            {
                Session = session,
                Time = time,
                IsRaw = r.Outcome == "raw",
                IsHeard = r.Outcome == "original",
                Languages = r.Languages != "" ? r.Languages : r.Channel == "发送" ? "zh>en" : "en>zh",
                Source = r.Outcome == "raw" && r.Source.Length == 0 ? T("原声 {0} 秒", r.AudioSeconds.ToString("0.0")) : r.Source,
                Translation = r.Outcome == "done" ? r.Translation : "",
                IsHistory = true,
                RecordingPath = recordings.Find(s.Start, r.Channel, r.Id, time),
            };
            if (r.Outcome is "done" or "raw" or "original") item.State = ItemState.Done;
            else
            {
                item.Note = SessionReport.OutcomeName(r.Outcome);
                item.State = r.Outcome == "error" ? ItemState.Error : ItemState.Skipped;
            }
            item.HasFeedback = flagged.Contains((r.Channel, r.Id));
            _host.Sessions.Remember(session, r);
            items.Add(item);
        }

        ClipPlayer.Stop();
        _timeline.ShowHistory(items);
        // 从第一句开始看（加卡片时会滚到底，等那些滚动做完再回到顶上）
        Ui("timelineTop");
        Toast(T("已打开 {0} 的记录（{1} 句），悬停某句可反馈", $"{s.Start:MM-dd HH:mm}", items.Count));
    }

    /// <summary>历史局里这一句当时的录音（开了“保存识别音频”才有）。</summary>
    private float[]? HistoryAudio(TimelineItem item)
    {
        try { return HistoryLog.ReadRecording(item.RecordingPath); }
        catch (Exception ex) { Log.Warn("读取历史录音失败：" + ex.Message); return null; }
    }
}
