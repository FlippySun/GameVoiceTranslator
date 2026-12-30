using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Language;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>把一个反复听错的词加进“我的术语”：(是不是中文词, 词, 翻成什么, 常被听成什么, 保留原名, 只在当前术语包) → 给用户看的说明。</summary>
public delegate string AddTerm(string from, string to, string word, string target, string misheard, bool keep, bool thisPack);

/// <summary>要复盘的一局（或随机抽的一批录音）。</summary>
public sealed record ReviewInput(string Subtitle, List<ReviewClip> Clips, Func<ReviewClip, bool> Marked);

public enum ReviewStage { Intro, Working, Listening }

/// <summary>复盘里的一句。</summary>
public sealed class ReviewItem : Observable
{
    private ReviewVerdict _verdict;
    private bool _editing;
    private string _editText = "", _reference = "";

    public ReviewItem(ReviewClip clip, string offline, bool marked)
    {
        Clip = clip;
        Offline = offline;
        Marked = marked;
        // 重听直接复用对话卡片的播放：不给译文，放的就是当时的原声录音
        Player = new TimelineItem(clip.Channel, clip.Id) { IsHistory = true, RecordingPath = clip.AudioPath, Source = clip.Recognized };
    }

    public ReviewClip Clip { get; }
    public string Offline { get; }
    public bool Marked { get; }
    public TimelineItem Player { get; }

    public bool IsMe => Clip.IsMe;
    public string Who => IsMe ? T("我") : T("队友");
    public string TimeText => Clip.Time.ToString("MM-dd HH:mm:ss");
    public string MarkedText => Marked ? T("游戏里标记过") : "";
    public string Recognized => string.IsNullOrEmpty(Clip.Recognized) ? T("（没有识别出文字）") : Clip.Recognized;
    public bool ShowOffline => !string.IsNullOrWhiteSpace(Offline) && SessionReview.Difference(Offline, Clip.Recognized) > 0;
    public string Translation => Clip.Translation;
    public bool HasTranslation => !string.IsNullOrWhiteSpace(Translation);

    public ReviewVerdict Verdict
    {
        get => _verdict;
        set { if (Set(ref _verdict, value)) RaiseState(); }
    }

    /// <summary>判“错”时填的实际内容。</summary>
    public string Reference
    {
        get => _reference;
        set { if (Set(ref _reference, value)) RaiseState(); }
    }

    public bool Editing { get => _editing; set => Set(ref _editing, value); }
    public string EditText { get => _editText; set => Set(ref _editText, value); }

    public bool Judged => Verdict != ReviewVerdict.None;
    public bool IsRight => Verdict == ReviewVerdict.Right;
    public bool IsWrong => Verdict == ReviewVerdict.Wrong;
    public bool IsUnclear => Verdict == ReviewVerdict.Unclear;

    public string StateText => Verdict switch
    {
        ReviewVerdict.Right => T("已记：听对了"),
        ReviewVerdict.Wrong => T("已记：实际是“{0}”", Reference),
        ReviewVerdict.Unclear => T("已记：听不清"),
        _ => "",
    };

    private void RaiseState()
    {
        Raise(nameof(Judged));
        Raise(nameof(IsRight));
        Raise(nameof(IsWrong));
        Raise(nameof(IsUnclear));
        Raise(nameof(StateText));
    }

    public void RefreshLanguage()
    {
        Raise(nameof(Who));
        Raise(nameof(MarkedText));
        Raise(nameof(Recognized));
        RaiseState();
    }
}

/// <summary>反复听错的一个词。</summary>
public sealed class ReviewWordItem : Observable
{
    private string _target = "", _heard;
    private string _done = "";

    public ReviewWordItem(ReviewWord word, string heard, LanguageConfig languages)
    {
        Word = word.Word;
        From = LanguageOf(Word, languages);
        To = From == languages.Speak ? languages.Send : languages.Hear;
        // 不用翻译的方向（队友说的就是我听的语言）：记成中英术语
        if (To == From) To = From == Lang.Zh ? Lang.En : Lang.Zh;
        Count = word.Count;
        _heard = heard;
    }

    public string Word { get; }
    public int Count { get; }
    /// <summary>这个词是哪种语言的、要翻成哪种语言。</summary>
    public string From { get; }
    public string To { get; }
    /// <summary>英文词翻成中文时可以不填：保留英文原名。</summary>
    public bool CanKeep => From == Lang.En && To == Lang.Zh;
    public string CountText => T("听错过 {0} 次", Count);
    public string TargetLabel => CanKeep ? T("中文叫法（不填就保留英文原名）") : T("翻成{0}", T(Lang.Get(To).Name));

    private static string LanguageOf(string word, LanguageConfig languages)
    {
        if (LanguageText.HasKana(word)) return Lang.Ja;
        if (LanguageText.HasHangul(word)) return Lang.Ko;
        if (LanguageText.HasCyrillic(word)) return Lang.Ru;
        if (!word.Any(TextUtil.IsCjk)) return Lang.En;
        // 只有汉字：我或队友说日语时可能是日语
        return languages.Speak != Lang.Zh && languages.Mate != Lang.Zh && (languages.Speak == Lang.Ja || languages.Mate == Lang.Ja) ? Lang.Ja : Lang.Zh;
    }
    public string Target { get => _target; set => Set(ref _target, value); }
    public string Heard { get => _heard; set => Set(ref _heard, value); }
    /// <summary>加好后的说明；空 = 还没加。</summary>
    public string Done { get => _done; set { if (Set(ref _done, value)) Raise(nameof(IsDone)); } }
    public bool IsDone => Done.Length > 0;
}

/// <summary>赛后复盘对话框。</summary>
public sealed partial class ReviewViewModel : ObservableObject
{
    private readonly AppServices _s;
    private readonly FeedbackStore _feedback;
    private readonly ReviewStore _marks;
    private readonly AddTerm _addTerm;
    private ReviewInput? _input;
    private bool _sample;
    private int _sampleSize = 60;
    private CancellationTokenSource? _cts;
    private bool _stopEarly;

    public ReviewViewModel(AppServices services, FeedbackStore feedback, AddTerm addTerm)
    {
        _s = services;
        _feedback = feedback;
        _marks = new ReviewStore(feedback.Directory);
        _addTerm = addTerm;
    }

    public ObservableCollection<ReviewItem> Items { get; } = new();
    public ObservableCollection<ReviewWordItem> Words { get; } = new();

    /// <summary>判完一句后要放下一句：让界面滚到它。</summary>
    public event Action<ReviewItem>? Focus;
    /// <summary>关掉了（主界面更新反馈条数）。</summary>
    public event Action? Closed;

    [ObservableProperty] private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIntro), nameof(IsWorking), nameof(IsListening), nameof(ShowStart))]
    private ReviewStage _stage;

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _subtitle = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStart))]
    private bool _canStart;
    [ObservableProperty] private bool _recordingOff;
    [ObservableProperty] private bool _showSampleSizes;
    [ObservableProperty] private bool _autoNext = true;

    public bool IsIntro => Stage == ReviewStage.Intro;
    public bool IsWorking => Stage == ReviewStage.Working;
    public bool IsListening => Stage == ReviewStage.Listening;
    public bool ShowStart => IsIntro && CanStart;
    public bool HasWords => Words.Count > 0;
    public bool IsSample20 => _sampleSize == 20;
    public bool IsSample60 => _sampleSize == 60;

    // ---------- 打开 ----------

    /// <summary>复盘一局。</summary>
    public void Open(ReviewInput input)
    {
        Reset();
        _sample = false;
        _input = input;
        Title = T("赛后复盘");
        Subtitle = input.Subtitle;
        ShowSampleSizes = false;
        ShowIntro();
        IsOpen = true;
    }

    /// <summary>随机抽查历史录音。</summary>
    public void OpenSample()
    {
        Reset();
        _sample = true;
        Title = T("随机抽查历史录音");
        Subtitle = T("从以前保存的队友录音里随机抽几句，听一听识别得对不对。");
        ShowSampleSizes = true;
        DrawSample();
        IsOpen = true;
    }

    private void Reset()
    {
        _cts?.Cancel();
        ClipPlayer.Stop();
        Items.Clear();
        Words.Clear();
        OnPropertyChanged(nameof(HasWords));
        Error = "";
        CountText = "";
        Stage = ReviewStage.Intro;
    }

    private void DrawSample()
    {
        var done = _marks.LoadAll().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clips = SessionReview.Sample(Log.LogDirectory, _sampleSize, Random.Shared, done, _s.Config.Languages.Mate);
        _input = new ReviewInput(Subtitle, clips, _ => false);
        ShowIntro();
    }

    private void ShowIntro()
    {
        var clips = _input!.Clips;
        RecordingOff = !_s.Config.Debug.SaveUtteranceAudio;
        CanStart = clips.Count > 0;
        if (clips.Count == 0)
        {
            Message = _sample
                ? T("没有可抽查的录音。开启“保存识别音频”后玩一局即可。")
                : RecordingOff
                    ? T("本局没有录音，无法复盘。开启“保存识别音频”后，下一局即可复盘。录音仅保存在本机。")
                    : T("这一局没有录音，没法复盘（录音可能已经被日志清理删掉了）。");
            return;
        }
        var minutes = clips.Sum(c => c.Seconds) / 60;
        var yuan = SessionReview.EstimateYuan(clips);
        Message = (_sample
                ? T("抽取了 {0} 句（共 {1} 分钟）。离线复听后请你判断当时识别是否正确。", clips.Count, minutes.ToString("0.0"))
                : T("本局有 {0} 句录音（共 {1} 分钟）。离线复听后，挑出最可能有误的句子请你确认。", clips.Count, minutes.ToString("0.0")))
            + "\n" + T("预计花费低于 ¥{0}，录音将发送至阿里云识别。", Math.Max(0.01, Math.Ceiling(yuan * 100) / 100).ToString("0.00"));
        // 识别接口每分钟有次数限制，长局要排队
        var wait = clips.Count / (double)SessionReview.PerMinute(SessionReview.Model);
        if (wait > 1) Message += "\n" + T("大约要 {0} 分钟，不想等可以中途点“先看已经听完的”。", Math.Ceiling(wait).ToString("0"));
    }

    [RelayCommand]
    private void SampleSize(string size)
    {
        _sampleSize = int.Parse(size);
        OnPropertyChanged(nameof(IsSample20));
        OnPropertyChanged(nameof(IsSample60));
        DrawSample();
    }

    [RelayCommand]
    private void EnableRecording()
    {
        _s.Config.Debug.SaveUtteranceAudio = true;
        _s.SaveConfig();
        RecordingOff = false;
        _s.Shell.Toast(T("已打开“保存识别音频”，下一次点开始时生效"));
    }

    // ---------- 重听 ----------

    [RelayCommand]
    private async Task Start()
    {
        var input = _input;
        if (input == null || input.Clips.Count == 0 || Stage == ReviewStage.Working) return;
        var key = SecretStore.GetApiKey();
        if (key == null) { Error = T("请先保存 API Key"); return; }
        Error = "";
        Stage = ReviewStage.Working;
        _stopEarly = false;
        var got = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        Progress = 0;
        ProgressText = T("正在重听 {0} / {1}", 0, input.Clips.Count);
        var cts = _cts = new CancellationTokenSource();
        var cfg = _s.Config.DashScope;
        var services = new DashScopeServices(cfg, key, _s.Terms.Current);
        var progress = new Progress<int>(n =>
        {
            if (cts.IsCancellationRequested) return;
            Progress = n / (double)input.Clips.Count;
            ProgressText = T("正在重听 {0} / {1}", n, input.Clips.Count);
        });
        try
        {
            var offline = await Task.Run(() => SessionReview.RecognizeAsync(input.Clips, async (clip, audio, ct) =>
            {
                await using var asr = services.StartAsr(new AsrRequest(SessionReview.LanguageHint(clip, _s.Config.Languages.Speak, _s.Config.Languages.Mate)) { Model = SessionReview.Model });
                asr.Push(audio);
                return got[clip.AudioPath] = (await asr.FinishAsync(ct)).Trim();
            }, progress, cts.Token, perMinute: SessionReview.PerMinute(SessionReview.Model)), cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowItems(input, offline);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 点了“先看已经听完的”：用已经拿到的部分挑
            if (_stopEarly && _cts == cts && !got.IsEmpty) ShowItems(input, new Dictionary<string, string>(got));
        }
        catch (Exception ex)
        {
            Log.Warn("复盘失败：" + ex.Message);
            Stage = ReviewStage.Intro;
            Error = T("重听失败：") + ServiceFailure.Title(ServiceFailure.Classify(ex));
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
        Stage = ReviewStage.Intro;
    }

    [RelayCommand]
    private void StopEarly()
    {
        _stopEarly = true;
        _cts?.Cancel();
    }

    private void ShowItems(ReviewInput input, Dictionary<string, string> offline)
    {
        var marks = _marks.LoadAll();
        IEnumerable<ReviewItem> items = _sample
            ? input.Clips.Select(c => new ReviewItem(c, offline.GetValueOrDefault(c.AudioPath, ""), false))
            : SessionReview.Pick(input.Clips, offline, input.Marked).Select(p => new ReviewItem(p.Clip, p.Offline, p.Marked));
        Items.Clear();
        foreach (var item in items)
        {
            // 之前判过的：直接带出来
            if (marks.TryGetValue(item.Clip.FileName, out var m))
            {
                item.Reference = m.Reference;
                item.Verdict = m.Verdict;
            }
            Items.Add(item);
        }
        Stage = ReviewStage.Listening;
        Message = Items.Count == 0 ? T("两次识别基本一致，没有挑出可疑的句子。") : "";
        UpdateCount();
        UpdateWords();
    }

    private void UpdateCount()
        => CountText = Items.Count == 0 ? "" : T("已听 {0} / {1}", Items.Count(i => i.Judged), Items.Count);

    // ---------- 判定 ----------

    [RelayCommand]
    private void Play(ReviewItem item) => _ = PlayAsync(item);

    private async Task PlayAsync(ReviewItem item)
    {
        try { await ClipPlayer.ToggleAsync(_s.Config, item.Player); }
        catch (Exception ex) { Log.Warn("复盘放录音失败：" + ex.Message); Error = T("播放失败：") + ex.Message; }
    }

    [RelayCommand]
    private void Right(ReviewItem item) => Judge(item, ReviewVerdict.Right, item.Clip.Recognized);

    [RelayCommand]
    private void Unclear(ReviewItem item) => Judge(item, ReviewVerdict.Unclear, "");

    [RelayCommand]
    private void Wrong(ReviewItem item)
    {
        item.EditText = item.Reference.Length > 0 && item.IsWrong ? item.Reference : item.ShowOffline ? item.Offline : item.Clip.Recognized;
        item.Editing = true;
    }

    [RelayCommand]
    private void SaveWrong(ReviewItem item)
    {
        var text = item.EditText.Trim();
        if (text.Length == 0) { Error = T("请填写实际说的话"); return; }
        Judge(item, ReviewVerdict.Wrong, text);
    }

    private void Judge(ReviewItem item, ReviewVerdict verdict, string reference)
    {
        var c = item.Clip;
        try
        {
            _marks.Save(new ReviewMark
            {
                File = c.FileName, Session = c.Session, Channel = c.Channel, Id = c.Id, Time = c.Time,
                Verdict = verdict, Recognized = c.Recognized, Offline = item.Offline, Reference = reference,
            });
            if (verdict == ReviewVerdict.Wrong) SaveFeedback(item, reference);
        }
        catch (Exception ex) { Error = T("保存失败：") + ex.Message; return; }
        Error = "";
        item.Editing = false;
        item.Reference = reference;
        item.Verdict = verdict;
        UpdateCount();
        if (verdict == ReviewVerdict.Wrong) UpdateWords();
        if (!AutoNext) return;
        var next = Items.SkipWhile(i => i != item).Skip(1).FirstOrDefault(i => !i.Judged);
        if (next == null) return;
        Focus?.Invoke(next);
        _ = PlayAsync(next);
    }

    /// <summary>听错的句子记成一条反馈（带录音），停止翻译或退出时整理成回归语料。</summary>
    private void SaveFeedback(ReviewItem item, string reference)
    {
        var c = item.Clip;
        var old = _feedback.Find(c.Session, c.Channel, c.Id);
        var types = old?.Types.ToList() ?? new List<string>();
        if (!types.Contains(FeedbackTypes.Misheard)) types.Add(FeedbackTypes.Misheard);
        var rec = old ?? new FeedbackRecord
        {
            Session = c.Session, Channel = c.Channel, Id = c.Id, Time = c.Time, Source = c.Recognized,
            Translation = c.Translation, Outcome = c.Outcome, Status = T("赛后复盘"),
            AppVersion = UpdateChecker.CurrentVersion.ToString(3), Pack = _s.Terms.Current.PackId,
        };
        rec.Types = types;
        rec.ExpectedSource = reference;
        _feedback.Save(rec, HistoryLog.ReadRecording(c.AudioPath));
    }

    // ---------- 反复听错的词 ----------

    private void UpdateWords()
    {
        var corrections = _marks.LoadAll().Values.Where(m => m.Verdict == ReviewVerdict.Wrong).Select(m => (m.Recognized, m.Reference))
            .Concat(_feedback.LoadAll().Where(f => f.ExpectedSource.Length > 0).Select(f => (f.Source, f.ExpectedSource)));
        var entries = _s.Terms.Current.Entries;
        bool Known(string w) => entries.Any(t => Lang.All.Any(l => t.NameIn(l.Code).Equals(w, StringComparison.OrdinalIgnoreCase)
            || t.AliasesIn(l.Code).Contains(w, StringComparer.OrdinalIgnoreCase)));
        var words = SessionReview.RecurringWords(corrections, Known);
        // 已经加好的留着显示结果
        var kept = Words.Where(w => w.IsDone || w.Target.Length > 0).ToDictionary(w => w.Word, StringComparer.OrdinalIgnoreCase);
        Words.Clear();
        foreach (var w in kept.Values.Where(w => w.IsDone)) Words.Add(w);
        foreach (var w in words.Take(8))
        {
            // “常被听成”只预填不是常用词、也不是别的术语的写法：把常用词当成错写法会把正常的话翻坏
            var heard = w.HeardAs.FirstOrDefault(h => h.Length >= 3 && !SessionReview.IsCommonWord(h) && !Known(h)) ?? "";
            Words.Add(kept.TryGetValue(w.Word, out var old) ? old : new ReviewWordItem(w, heard, _s.Config.Languages));
        }
        OnPropertyChanged(nameof(HasWords));
    }

    [RelayCommand]
    private void AddWord(ReviewWordItem word)
    {
        var target = word.Target.Trim();
        if (!word.CanKeep && target.Length == 0) { Error = T("请填写应该翻成什么"); return; }
        try
        {
            word.Done = _addTerm(word.From, word.To, word.Word, target, word.Heard.Trim(), word.CanKeep && target.Length == 0, true);
            Error = "";
        }
        catch (Exception ex) { Error = T("术语保存失败：") + ex.Message; }
    }

    // ---------- 关闭 ----------

    [RelayCommand]
    private void Close()
    {
        _cts?.Cancel();
        ClipPlayer.Stop();
        if (!IsOpen) return;
        IsOpen = false;
        Items.Clear();
        Words.Clear();
        _input = null;
        Closed?.Invoke();
    }

    public void RefreshLanguage()
    {
        foreach (var i in Items) i.RefreshLanguage();
        if (!IsOpen) return;
        Title = _sample ? T("随机抽查历史录音") : T("赛后复盘");
        if (Stage == ReviewStage.Intro) ShowIntro();
        UpdateCount();
    }

    // 截图用：直接摆出一屏示例
    public void ShowDemo(IReadOnlyList<ReviewItem> items, IReadOnlyList<ReviewWordItem> words)
    {
        Title = T("赛后复盘");
        Subtitle = "12-22 21:03 – 22:14";
        _input = new ReviewInput(Subtitle, items.Select(i => i.Clip).ToList(), _ => false);
        Stage = ReviewStage.Listening;
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        Words.Clear();
        foreach (var w in words) Words.Add(w);
        OnPropertyChanged(nameof(HasWords));
        Message = "";
        UpdateCount();
        IsOpen = true;
    }
}
