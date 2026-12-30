using GVT.App.ViewModels;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Language;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>对话卡片上的反馈、停止翻译后的本局总结。</summary>
public partial class MainWindow
{
    private readonly FeedbackStore _feedback;
    private TimelineItem? _fbItem;
    private FeedbackRecord? _fbExisting;

    private void InitFeedback()
    {
        var d = _shell.Feedback;
        foreach (var tag in new[] { FeedbackTypes.Misheard, FeedbackTypes.Mistranslated, FeedbackTypes.ShouldNotSkip, FeedbackTypes.ShouldNotPlay, FeedbackTypes.TooSlow, FeedbackTypes.Other })
            d.Types.Add(new FeedbackType(tag));
        d.SaveCommand = new RelayCommand(SaveFeedback);
        d.CancelCommand = new RelayCommand(() => d.IsOpen = false);
        d.DeleteCommand = new RelayCommand(DeleteFeedback);
        d.LookupCommand = new RelayCommand(LookupFeedbackTerm);
        _diagVm.RefreshFeedbackCount();
    }

    // ---------- 一局结束 ----------

    /// <summary>停止翻译后：弹出本局总结、把反馈转成回归语料。</summary>
    private void OnSessionEnded(EndedSession ended)
    {
        Log.Info("本局报告：" + ended.Text.Replace("\n", "；"));
        _sessionVm.Show(ended, (channel, id) => _timeline.Items
            .FirstOrDefault(i => i.IsMate && i.Session == ended.Session && i.Id == id && i.Channel == channel)?.Who);
        // 窗口收在托盘里：不抢游戏的焦点，气泡提示一下，打开窗口时总结还在
        if (!IsVisible) _tray?.ShowHint(T("本局总结"), ended.Text);
        _ = RebuildCorpusAsync();
    }

    private async Task<(string Text, double CostYuan)> SummarizeSessionAsync(IReadOnlyList<TranscriptLine> lines, CancellationToken ct)
    {
        var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException(T("请先保存 API Key"));
        var (text, charge) = await SessionSummarizer.SummarizeAsync(_cfg.DashScope, key, lines, _terms.Current.GameEn, Loc.Instance.Language, _cfg.Languages, ct);
        UpdateBudgetTexts(); // 左下角的今日花费
        return (text, Pricing.Cost(charge, _cfg.Budget));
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

    private void OpenFeedback(TimelineItem item)
    {
        if (item.IsSystem) return;
        _fbItem = item;
        _fbExisting = string.IsNullOrEmpty(item.Session) ? null : _feedback.Find(item.Session, item.Channel, item.Id);

        var d = _shell.Feedback;
        d.Title = item.IsMe ? T("反馈我说的这句话") : T("反馈队友说的这句话");
        d.SourceLine = (item.IsMe ? T("我说：") : T("队友说：")) + (string.IsNullOrEmpty(item.Source) ? T("（没有识别出文字）") : item.Source);
        d.TranslationLine = string.IsNullOrEmpty(item.Translation) ? "" : (item.IsMe ? T("队友听到：") : T("我听到：")) + item.Translation;
        var lat = LatencyFor(item);
        d.StatusLine = item.StateText + (lat?.EndToPlayMs is { } ms ? " · " + T("说完到出声 {0} 秒", (ms / 1000).ToString("0.00")) : "");

        var types = _fbExisting?.Types ?? new List<string>();
        foreach (var t in d.Types) t.Checked = types.Contains(t.Tag);
        d.ExpectedSource = _fbExisting?.ExpectedSource ?? "";
        d.ExpectedTranslation = _fbExisting?.ExpectedTranslation ?? "";
        d.Note = _fbExisting?.Note ?? "";

        d.TermOpen = false;
        var (from, to) = LanguagesOf(item);
        // 没翻译的句子（原声、只记录、无需翻译）没有译法可改
        d.CanFixTerm = from != to;
        d.TermWordLabel = T("{0}说法", LanguageName(from));
        d.TermTargetLabel = T("应该翻成（{0}）", LanguageName(to));
        d.TermWord = _fbExisting?.TermWord ?? "";
        d.TermTarget = _fbExisting?.TermTarget ?? "";
        d.TermMisheard = "";
        d.TermKeep = false;
        d.CanKeep = CanKeep(from, to);
        d.TermThisPack = true;
        d.ThisPackText = T("只在“{0}”里生效", T(_terms.Current.PackName));

        d.CanDelete = _fbExisting != null;
        d.Error = "";
        d.IsOpen = true;
    }

    private LatencyRecord? LatencyFor(TimelineItem item) => _host.Sessions.Latency(item.Session, item.Channel, item.Id);

    /// <summary>填了一个已有的术语：把它现在的译法带出来，方便在上面改。</summary>
    private void LookupFeedbackTerm()
    {
        var d = _shell.Feedback;
        if (_fbItem == null || d.TermTarget.Length > 0) return;
        var (from, to) = LanguagesOf(_fbItem);
        var existing = FindTerm(d.TermWord.Trim(), from);
        if (existing == null) return;
        d.TermTarget = to == Lang.Zh && existing.KeepOriginal ? "" : existing.NameIn(to);
        d.TermKeep = existing.KeepOriginal;
    }

    /// <summary>这张卡片是从哪种语言翻成哪种语言的。</summary>
    private static (string From, string To) LanguagesOf(TimelineItem item)
    {
        var parts = item.Languages.Split('>');
        return parts.Length == 2 ? (parts[0], parts[1]) : item.IsMe ? (Lang.Zh, Lang.En) : (Lang.En, Lang.Zh);
    }

    private static string LanguageName(string lang) => T(Lang.Get(lang).Name);

    /// <summary>“中文里保留英文原名”只在英译中时有意义。</summary>
    private static bool CanKeep(string from, string to) => from == Lang.En && to == Lang.Zh;

    private GlossaryEntry? FindTerm(string word, string lang)
    {
        if (word.Length == 0) return null;
        return _terms.Current.Entries.FirstOrDefault(t => t.NameIn(lang).Equals(word, StringComparison.OrdinalIgnoreCase)
            || t.AliasesIn(lang).Contains(word, StringComparer.OrdinalIgnoreCase));
    }
    private void DeleteFeedback()
    {
        if (_fbExisting != null) _feedback.Remove(_fbExisting);
        if (_fbItem != null) _fbItem.HasFeedback = false;
        _shell.Feedback.IsOpen = false;
        _diagVm.RefreshFeedbackCount();
        Toast(T("已撤销这条反馈"));
    }

    private void SaveFeedback()
    {
        var item = _fbItem;
        if (item == null) return;
        var d = _shell.Feedback;
        var types = d.Types.Where(t => t.Checked).Select(t => t.Tag).ToList();
        bool termFix = d.CanFixTerm && d.TermOpen;
        var word = d.TermWord.Trim();
        var target = d.TermTarget.Trim();
        var misheard = d.TermMisheard.Trim();
        var (from, to) = LanguagesOf(item);
        bool keep = d.TermKeep && CanKeep(from, to);

        if (types.Count == 0 && !termFix) { d.Error = T("请至少选一个问题类型，或者改正术语"); return; }
        if (termFix)
        {
            if (word.Length == 0) { d.Error = T("请填写{0}说法", LanguageName(from)); return; }
            if (target.Length == 0 && !keep && FindTerm(word, from) == null)
            { d.Error = T("请填写应该翻成什么") + (CanKeep(from, to) ? T("，或者勾选“中文里保留英文原名”") : ""); return; }
        }

        string termDone = "";
        if (termFix)
        {
            try { termDone = ApplyTermFix(from, to, word, target, misheard, keep, d.TermThisPack); }
            catch (Exception ex) { d.Error = T("术语保存失败：") + ex.Message; return; }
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
            ExpectedSource = d.ExpectedSource.Trim(),
            ExpectedTranslation = d.ExpectedTranslation.Trim(),
            Note = d.Note.Trim(),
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
        catch (Exception ex) { d.Error = T("保存失败：") + ex.Message; return; }

        // 队友这句翻错了：本机快取里如果有这句，删掉，下次重新交给翻译模型
        if (!item.IsMe && types.Contains(FeedbackTypes.Mistranslated) && !string.IsNullOrWhiteSpace(item.Source))
        {
            if (_host.Engine?.Quick is { } quick) quick.Forget(item.Source);
            else TranslationCache.ForgetInFile(System.IO.Path.Combine(AppConfig.ConfigDirectory, "translation-cache.json"), QuickTranslations.Normalize(item.Source));
        }

        item.HasFeedback = true;
        d.IsOpen = false;
        _diagVm.RefreshFeedbackCount();
        Toast(termDone.Length > 0 ? T("已记下，") + termDone : T("已记下这条反馈，停止翻译时会整理成回归语料"));
    }

    private float[]? FindAudio(TimelineItem item)
        => _host.Sessions.Audio(_host.Engine, item.Session, item.Channel, item.Id) ?? HistoryAudio(item);

    /// <summary>
    /// 把“这个词 → 应该翻成 / 被听成了”写进我的术语。已有这个词就在它的基础上改（保留别名等），没有就新建。
    /// 返回给用户看的说明。
    /// </summary>
    private string ApplyTermFix(string from, string to, string word, string target, string misheard, bool keep, bool thisPack)
    {
        var existing = FindTerm(word, from);
        var e = existing?.Clone() ?? new GlossaryEntry { Category = "其他", Note = "对话记录里改正", Hotword = true };
        // 两种语言都不是英文时，英文一栏空着：填进日语、韩语原话会让“发英文”照着它翻
        if (existing == null) e.SetNames(from, word, Array.Empty<string>());
        if (to == Lang.Zh)
        {
            if (CanKeep(from, to)) e.KeepOriginal = keep;
            else if (target.Length > 0) e.KeepOriginal = false; // 填了中文译法就按它翻
            if (target.Length > 0) e.Zh = target;
            else if (keep) e.Zh = e.En;
        }
        else if (target.Length > 0) e.SetNames(to, target, e.AliasesIn(to));
        if (misheard.Length > 0 && !e.Misheard.Contains(misheard, StringComparer.OrdinalIgnoreCase)) e.Misheard.Add(misheard);
        e.Pack = thisPack ? _terms.Current.PackId : null;
        e.Disabled = false;
        _terms.UpsertMy(e);
        return T("“{0}”以后翻成“{1}”", e.NameIn(from), e.TargetIn(to)) + (misheard.Length > 0 ? T("，听成“{0}”时也按它翻", misheard) : "");
    }
}
