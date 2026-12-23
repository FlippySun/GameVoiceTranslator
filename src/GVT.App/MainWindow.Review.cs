using System.IO;
using System.Windows;
using GVT.App.Models;
using GVT.App.ViewModels;
using GVT.Core.Audio;
using GVT.Core.Feedback;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>赛后复盘的入口，和游戏里“刚才那句不对”的按键。</summary>
public partial class MainWindow
{
    private ReviewViewModel _review = null!;
    /// <summary>刚结束的那一局（本局报告上的“复盘这一局”用）。</summary>
    private (string CsvPath, DateTime Start, string Session)? _lastSession;

    private void InitReview()
    {
        _review = new ReviewViewModel(_services, _feedback, ApplyTermFix);
        ReviewView.DataContext = _review;
        _review.Closed += UpdateFeedbackCount;
    }

    private static string UtteranceDir => Path.Combine(Log.LogDirectory, "utterances");

    private void ReportReview_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSession is { } s) OpenReview(s.CsvPath, s.Start, s.Session);
    }

    private void HistoryReview_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not HistorySession s) return;
        HistoryDialog.Visibility = Visibility.Collapsed;
        OpenReview(s.FilePath, s.Start, FeedbackSession(s, _feedback.LoadAll()));
    }

    private void ReviewSample_Click(object sender, RoutedEventArgs e)
    {
        HistoryDialog.Visibility = Visibility.Collapsed;
        if (_engine != null) { Toast(T("请先停止翻译，再复盘")); return; }
        try { _review.OpenSample(); }
        catch (Exception ex) { Toast(T("读取历史记录失败：") + ex.Message); }
    }

    private void OpenReview(string csvPath, DateTime start, string session)
    {
        if (_engine != null) { Toast(T("请先停止翻译，再复盘")); return; }
        _reportTimer.Stop();
        ReportBox.Visibility = Visibility.Collapsed;
        try
        {
            var rows = File.Exists(csvPath) ? HistoryLog.Load(csvPath) : new List<HistoryRow>();
            // 游戏里按过“刚才那句不对”的句子；当时没开“保存识别音频”的话，录音只在反馈文件夹里
            var marked = _feedback.LoadAll().Where(f => f.Session == session && f.Types.Contains(FeedbackTypes.Marked))
                .ToDictionary(f => (f.Channel, f.Id), f => f.AudioFile);
            var clips = SessionReview.FromSession(rows, start, session, new HistoryLog.RecordingIndex(UtteranceDir),
                (channel, id) => marked.TryGetValue((channel, id), out var file) && file.Length > 0 ? Path.Combine(_feedback.AudioDirectory, file) : null);
            var subtitle = rows.Count > 0 ? $"{start:MM-dd HH:mm} – {rows[^1].Time:HH:mm}" : $"{start:MM-dd HH:mm}";
            _review.Open(new ReviewInput(subtitle, clips, c => marked.ContainsKey((c.Channel, c.Id))));
        }
        catch (Exception ex)
        {
            Log.Warn("打开复盘失败：" + ex.Message);
            Toast(T("读取历史记录失败：") + ex.Message);
        }
    }

    /// <summary>截图检查用的示例（--shot）。</summary>
    private void ShowReviewDemo()
    {
        ReviewClip Clip(long id, string channel, string text, string translation)
            => new("demo", channel, id, DateTime.Today.AddHours(21).AddMinutes(12).AddSeconds(id * 37), text, translation, "done", $"demo-{id}.wav", 2.4);
        var items = new[]
        {
            new ReviewItem(Clip(1, "接收", "Two on the roof at Vegas nation.", "维加斯那边楼顶有两个人。"), "Two on the roof at the gas station.", marked: true),
            new ReviewItem(Clip(2, "接收", "He's hiding behind the quill on sign.", "他躲在羽毛笔上的牌子后面。"), "He's hiding behind the Quillon sign.", marked: false),
            new ReviewItem(Clip(3, "发送", "快去老地方集合", "Get to the old spot."), "快去奎龙地铁站集合", marked: false),
        };
        items[1].Reference = "He's hiding behind the Quillon sign.";
        items[1].Verdict = ReviewVerdict.Wrong;
        var words = new[] { new ReviewWordItem(new ReviewWord("Quillon", 3, new[] { "quill on" }), "quill on") };
        _review.ShowDemo(items, words);
    }

    /// <summary>
    /// 这一局在反馈里用的标识。当时记下的是点“开始”那一刻，比延迟表的文件名早一两秒：沿用它，已反馈的句子才对得上。
    /// </summary>
    private static string FeedbackSession(HistorySession s, IEnumerable<FeedbackRecord> feedback)
        => feedback.Select(f => f.Session).Distinct()
            .FirstOrDefault(x => HistoryLog.ParseStamp(x) is { } t && Math.Abs((t - s.Start).TotalSeconds) <= 10) ?? s.Session;

    /// <summary>
    /// 游戏里按了“刚才那句不对”：最近出完结果的那一句记成一条反馈（带录音），耳机里响一声。
    /// 具体哪里不对，停止翻译后在复盘里听一遍再填。
    /// </summary>
    private void FlagLast()
    {
        var item = _timeline.Items.LastOrDefault(i => (i.IsMe || i.IsMate) && i.Session == _report?.Session
            && i.State is not (ItemState.Listening or ItemState.Translating) && (i.Source.Length > 0 || i.Translation.Length > 0));
        if (item == null) { Toast(T("还没有可以标记的句子")); return; }
        try
        {
            var lat = LatencyFor(item);
            var rec = _feedback.Find(item.Session, item.Channel, item.Id) ?? new FeedbackRecord
            {
                Session = item.Session, Time = item.Time, Channel = item.Channel, Id = item.Id,
                Source = item.Source, Translation = item.Translation, Outcome = lat?.Outcome ?? "", Status = item.StateText,
                EndToPlayMs = lat?.EndToPlayMs, AppVersion = UpdateChecker.CurrentVersion.ToString(3), Pack = _terms.Current.PackId,
            };
            if (!rec.Types.Contains(FeedbackTypes.Marked)) rec.Types.Add(FeedbackTypes.Marked);
            _feedback.Save(rec, FindAudio(item));
            item.HasFeedback = true;
            UpdateFeedbackCount();
            _engine?.PlayCue(Cue.Marked);
            Toast(T("记下了，停止翻译后可以复盘这一句"));
        }
        catch (Exception ex)
        {
            Log.Warn("记录“刚才那句不对”失败：" + ex.Message);
            Toast(T("保存失败：") + ex.Message);
        }
    }
}
