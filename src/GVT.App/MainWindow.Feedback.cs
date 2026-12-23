using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>对话卡片上的反馈、本局报告、导出反馈包。</summary>
public partial class MainWindow
{
    private FeedbackStore _feedback = null!;
    private SessionReport? _report;
    /// <summary>(局, 方向, 句子 id) → 这句的延迟记录（反馈里附上结果和耗时）。</summary>
    private readonly Dictionary<(string, string, long), LatencyRecord> _latencyIndex = new();
    /// <summary>停止翻译时留下的最近几句录音（停止后还能反馈并附上录音）。</summary>
    private (string Session, Dictionary<(string Channel, long Id), float[]> Audio)? _lastAudio;
    private readonly DispatcherTimer _reportTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private TimelineItem? _fbItem;
    private FeedbackRecord? _fbExisting;

    private void InitFeedback()
    {
        _feedback = new FeedbackStore(AppConfig.ConfigDirectory);
        // 鼠标停在报告上时不收起
        _reportTimer.Tick += (_, _) => { if (ReportBox.IsMouseOver) return; _reportTimer.Stop(); ReportBox.Visibility = Visibility.Collapsed; };
        UpdateFeedbackCount();
    }

    private void UpdateFeedbackCount()
    {
        int n = _feedback.LoadAll().Count;
        FeedbackCountText.Text = n == 0 ? T("还没有反馈过") : T("共 {0} 条反馈", n);
    }

    // ---------- 一局的开始与结束 ----------

    /// <summary>点开始时调用：新的一局。</summary>
    private void BeginSessionReport()
    {
        _report = new SessionReport(DateTime.Now);
        _timeline.NewSession(_report.Session);
    }

    private void RecordLatency(LatencyRecord r)
    {
        _report?.Add(r);
        if (_report != null) _latencyIndex[(_report.Session, r.Channel, r.Id)] = r;
    }

    /// <summary>停止翻译时调用（引擎还没释放）：留下录音、弹出本局报告、把反馈转成回归语料。</summary>
    private void EndSessionReport(Engine engine)
    {
        if (_report == null) return;
        _lastAudio = (_report.Session, engine.RecentAudioSnapshot());
        _lastSession = (engine.LatencyCsvPath, _report.Start, _report.Session);
        ReportReviewBtn.Visibility = _report.Stats("接收").Total + _report.Stats("发送").Total > 0 ? Visibility.Visible : Visibility.Collapsed;
        int flagged = _feedback.LoadAll().Count(f => f.Session == _report.Session);
        var text = _report.Build(DateTime.Now, engine.Usage.CostYuan, flagged);
        Log.Info("本局报告：" + text.Replace("\n", "；"));
        ShowReport(text);
        _ = RebuildCorpusAsync();
    }

    private void ShowReport(string text)
    {
        if (!IsVisible && _tray != null)
        {
            _tray?.ShowHint(T("本局报告"), text);
            return;
        }
        ReportText.Text = text;
        ReportBox.Visibility = Visibility.Visible;
        ReportBox.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        _reportTimer.Stop();
        _reportTimer.Start();
    }

    private void ReportClose_Click(object sender, RoutedEventArgs e)
    {
        _reportTimer.Stop();
        ReportBox.Visibility = Visibility.Collapsed;
    }

    private async Task RebuildCorpusAsync()
    {
        try
        {
            var r = await Task.Run(_feedback.RebuildCorpus);
            if (r.Translation + r.Manual + r.Asr > 0)
                Log.Info($"反馈已转成回归语料：翻译 {r.Translation} 句、需人工核对 {r.Manual} 句、识别 {r.Asr} 段（{_feedback.CorpusDirectory}）");
        }
        catch (Exception ex) { Log.Warn("生成回归语料失败：" + ex.Message); }
    }

    /// <summary>退出时（同步）：把反馈转成回归语料。</summary>
    private void RebuildCorpusOnExit()
    {
        try { _feedback.RebuildCorpus(); } catch (Exception ex) { Log.Warn("生成回归语料失败：" + ex.Message); }
    }

    // ---------- 反馈对话框 ----------

    private void Feedback_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TimelineItem item || item.IsSystem) return;
        _fbItem = item;
        _fbExisting = string.IsNullOrEmpty(item.Session) ? null : _feedback.Find(item.Session, item.Channel, item.Id);

        FbTitle.Text = item.IsMe ? T("反馈我说的这句话") : T("反馈队友说的这句话");
        FbSource.Text = (item.IsMe ? T("我说：") : T("队友说：")) + (string.IsNullOrEmpty(item.Source) ? T("（没有识别出文字）") : item.Source);
        FbTranslation.Text = string.IsNullOrEmpty(item.Translation) ? "" : (item.IsMe ? T("队友听到：") : T("我听到：")) + item.Translation;
        FbTranslation.Visibility = string.IsNullOrEmpty(item.Translation) ? Visibility.Collapsed : Visibility.Visible;
        var lat = LatencyFor(item);
        FbStatus.Text = item.StateText + (lat?.EndToPlayMs is { } ms ? " · " + T("说完到出声 {0} 秒", (ms / 1000).ToString("0.00")) : "");

        var types = _fbExisting?.Types ?? new List<string>();
        foreach (CheckBox c in FbTypes.Children) c.IsChecked = types.Contains(c.Tag as string ?? "");
        FbExpectedSource.Text = _fbExisting?.ExpectedSource ?? "";
        FbExpectedTranslation.Text = _fbExisting?.ExpectedTranslation ?? "";
        FbNote.Text = _fbExisting?.Note ?? "";

        FbTermToggle.IsChecked = false;
        FbTermPanel.Visibility = Visibility.Collapsed;
        FbTermWordLabel.Text = item.IsMe ? T("中文说法") : T("英文说法");
        FbTermTargetLabel.Text = item.IsMe ? T("应该翻成（英文）") : T("应该翻成（中文）");
        FbTermWord.Text = _fbExisting?.TermWord ?? "";
        FbTermTarget.Text = _fbExisting?.TermTarget ?? "";
        FbTermMisheard.Text = "";
        FbTermKeep.IsChecked = false;
        FbTermKeep.Visibility = item.IsMe ? Visibility.Collapsed : Visibility.Visible;
        FbTermThisPack.IsChecked = true;
        FbTermThisPackText.Text = T("只在“{0}”里生效", T(_terms.Current.PackName));

        FbDeleteBtn.Visibility = _fbExisting != null ? Visibility.Visible : Visibility.Collapsed;
        FbError.Text = "";
        FeedbackDialog.Visibility = Visibility.Visible;
    }

    private LatencyRecord? LatencyFor(TimelineItem item)
        => _latencyIndex.TryGetValue((item.Session, item.Channel, item.Id), out var r) ? r : null;

    private void FbTermToggle_Click(object sender, RoutedEventArgs e)
        => FbTermPanel.Visibility = FbTermToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>填了一个已有的术语：把它现在的译法带出来，方便在上面改。</summary>
    private void FbTermWord_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_fbItem == null || FbTermTarget.Text.Length > 0) return;
        var existing = FindTerm(FbTermWord.Text.Trim(), _fbItem.IsMe);
        if (existing == null) return;
        FbTermTarget.Text = _fbItem.IsMe ? existing.En : existing.KeepOriginal ? "" : existing.Zh;
        FbTermKeep.IsChecked = existing.KeepOriginal;
    }

    private GlossaryEntry? FindTerm(string word, bool chinese)
    {
        if (word.Length == 0) return null;
        return _terms.Current.Entries.FirstOrDefault(t => chinese
            ? t.Zh == word || t.ZhAliases.Contains(word)
            : t.En.Equals(word, StringComparison.OrdinalIgnoreCase) || t.EnAliases.Contains(word, StringComparer.OrdinalIgnoreCase));
    }

    private void FbCancel_Click(object sender, RoutedEventArgs e) => FeedbackDialog.Visibility = Visibility.Collapsed;

    private void FbDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_fbExisting != null) _feedback.Remove(_fbExisting);
        if (_fbItem != null) _fbItem.HasFeedback = false;
        FeedbackDialog.Visibility = Visibility.Collapsed;
        UpdateFeedbackCount();
        Toast(T("已撤销这条反馈"));
    }

    private void FbSave_Click(object sender, RoutedEventArgs e)
    {
        var item = _fbItem;
        if (item == null) return;
        var types = FbTypes.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        bool termFix = FbTermToggle.IsChecked == true;
        var word = FbTermWord.Text.Trim();
        var target = FbTermTarget.Text.Trim();
        var misheard = FbTermMisheard.Text.Trim();
        bool keep = FbTermKeep.IsChecked == true && !item.IsMe;

        if (types.Count == 0 && !termFix) { FbError.Text = T("请至少选一个问题类型，或者改正术语"); return; }
        if (termFix)
        {
            if (word.Length == 0) { FbError.Text = item.IsMe ? T("请填写中文说法") : T("请填写英文说法"); return; }
            if (target.Length == 0 && !keep && FindTerm(word, item.IsMe) == null)
            { FbError.Text = T("请填写应该翻成什么") + (item.IsMe ? "" : T("，或者勾选“中文里保留英文原名”")); return; }
        }

        string termDone = "";
        if (termFix)
        {
            try { termDone = ApplyTermFix(item.IsMe, word, target, misheard, keep, FbTermThisPack.IsChecked == true); }
            catch (Exception ex) { FbError.Text = T("术语保存失败：") + ex.Message; return; }
        }

        var lat = LatencyFor(item);
        var rec = new FeedbackRecord
        {
            Session = string.IsNullOrEmpty(item.Session) ? "demo" : item.Session,
            Time = item.Time,
            Channel = item.Channel,
            Id = item.Id,
            Source = item.Source,
            Translation = item.Translation,
            Outcome = lat?.Outcome ?? "",
            Status = item.StateText,
            EndToPlayMs = lat?.EndToPlayMs,
            Types = types,
            ExpectedSource = FbExpectedSource.Text.Trim(),
            ExpectedTranslation = FbExpectedTranslation.Text.Trim(),
            Note = FbNote.Text.Trim(),
            TermWord = termFix ? word : _fbExisting?.TermWord ?? "",
            TermTarget = termFix ? (keep && target.Length == 0 ? word : target) : _fbExisting?.TermTarget ?? "",
            AppVersion = UpdateChecker.CurrentVersion.ToString(3),
            Pack = _terms.Current.PackId,
            AudioFile = _fbExisting?.AudioFile ?? "",
        };
        try
        {
            _feedback.Save(rec, FindAudio(item));
        }
        catch (Exception ex) { FbError.Text = T("保存失败：") + ex.Message; return; }

        // 队友这句翻错了：本机快取里如果有这句，删掉，下次重新交给翻译模型
        if (!item.IsMe && types.Contains(FeedbackTypes.Mistranslated) && !string.IsNullOrWhiteSpace(item.Source))
        {
            if (_engine?.Quick is { } quick) quick.Forget(item.Source);
            else TranslationCache.ForgetInFile(System.IO.Path.Combine(AppConfig.ConfigDirectory, "translation-cache.json"), QuickTranslations.Normalize(item.Source));
        }

        item.HasFeedback = true;
        FeedbackDialog.Visibility = Visibility.Collapsed;
        UpdateFeedbackCount();
        Toast(termDone.Length > 0 ? T("已记下，") + termDone : T("已记下这条反馈，停止翻译时会整理成回归语料"));
    }

    private float[]? FindAudio(TimelineItem item)
    {
        if (_engine != null && _report != null && item.Session == _report.Session)
            return _engine.RecentAudio(item.Channel, item.Id);
        if (_lastAudio is { } last && last.Session == item.Session && last.Audio.TryGetValue((item.Channel, item.Id), out var a))
            return a;
        return HistoryAudio(item);
    }

    /// <summary>
    /// 把“这个词 → 应该翻成 / 被听成了”写进我的术语。已有这个词就在它的基础上改（保留别名等），没有就新建。
    /// 返回给用户看的说明。
    /// </summary>
    private string ApplyTermFix(bool me, string word, string target, string misheard, bool keep, bool thisPack)
    {
        var existing = FindTerm(word, me);
        var e = existing?.Clone() ?? new GlossaryEntry { Category = "其他", Note = "对话记录里改正", Hotword = true };
        if (me)
        {
            if (existing == null) e.Zh = word;
            if (target.Length > 0) e.En = target;
        }
        else
        {
            if (existing == null) e.En = word;
            e.KeepOriginal = keep;
            if (target.Length > 0) e.Zh = target;
            else if (keep) e.Zh = e.En;
        }
        if (misheard.Length > 0 && !e.Misheard.Contains(misheard, StringComparer.OrdinalIgnoreCase)) e.Misheard.Add(misheard);
        e.Pack = thisPack ? _terms.Current.PackId : null;
        e.Disabled = false;
        _terms.UpsertMy(e);
        var to = me ? e.En : e.ZhTarget;
        return T("“{0}”以后翻成“{1}”", me ? e.Zh : e.En, to) + (misheard.Length > 0 ? T("，听成“{0}”时也按它翻", misheard) : "");
    }

    // ---------- 导出反馈包 ----------

    private void ExportFeedback_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("压缩包 (*.zip)|*.zip"),
            FileName = $"GVT-feedback-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Title = T("导出反馈包（日志里有你和队友说过的话，分享前请确认）"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            int n = _feedback.ExportPackage(dlg.FileName, ExportAudioCheck.IsChecked == true, AppConfig.ConfigDirectory, UpdateChecker.CurrentVersion.ToString(3));
            Toast(T("已导出 {0}（{1} 个文件，不含 API Key）", Path.GetFileName(dlg.FileName), n));
        }
        catch (Exception ex) { Toast(T("导出失败：") + ex.Message); }
    }
}
