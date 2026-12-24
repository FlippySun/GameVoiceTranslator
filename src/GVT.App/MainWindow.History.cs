using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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

        HistoryList.Children.Clear();
        foreach (var s in sessions)
        {
            var btn = new Button { Style = (Style)FindResource("HistoryRow"), Tag = s };
            btn.Click += HistorySession_Click;
            var panel = new DockPanel();
            var count = new TextBlock
            {
                Text = T("{0} 句（翻译 {1} 句）", s.Total, s.Done),
                Style = (Style)FindResource("T.Caption"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(count, Dock.Right);
            panel.Children.Add(count);
            panel.Children.Add(new TextBlock
            {
                Text = $"{s.Start:yyyy-MM-dd}  {s.Start:HH:mm} – {s.End:HH:mm}",
                Foreground = (System.Windows.Media.Brush)FindResource("B.Text"),
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
            });
            btn.Content = panel;
            var review = new Button
            {
                Style = (Style)FindResource("BtnBase"), Content = T("复盘"), Tag = s,
                Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 8),
                ToolTip = T("把这一局的录音重听一遍，挑出最可能听错的几句"),
            };
            review.Click += HistoryReview_Click;
            DockPanel.SetDock(review, Dock.Right);
            var line = new DockPanel();
            line.Children.Add(review);
            line.Children.Add(btn);
            HistoryList.Children.Add(line);
        }
        HistoryEmpty.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryDialog.Visibility = Visibility.Visible;
    }

    private void HistoryCancel_Click(object sender, RoutedEventArgs e) => HistoryDialog.Visibility = Visibility.Collapsed;

    private void HistorySession_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not HistorySession s) return;
        HistoryDialog.Visibility = Visibility.Collapsed;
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
        Dispatcher.BeginInvoke(() => PageHome.TimelineScroll?.ScrollToHome(), DispatcherPriority.ContextIdle);
        Toast(T("已打开 {0} 的记录（{1} 句），悬停某句可反馈", $"{s.Start:MM-dd HH:mm}", items.Count));
    }

    /// <summary>历史局里这一句当时的录音（开了“保存识别音频”才有）。</summary>
    private float[]? HistoryAudio(TimelineItem item)
    {
        try { return HistoryLog.ReadRecording(item.RecordingPath); }
        catch (Exception ex) { Log.Warn("读取历史录音失败：" + ex.Message); return null; }
    }
}
