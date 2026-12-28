using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Markup;
using GVT.Core.Localization;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.Models;

/// <summary>列表行等小对象的属性通知基类（CommunityToolkit.Mvvm 的 ObservableObject，保留原来的 Set / Raise 写法）。</summary>
public abstract class Observable : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) => SetProperty(ref field, value, name);

    protected void Raise([CallerMemberName] string? name = null) => OnPropertyChanged(name);
}

/// <summary>Holding：我说的译音准备好了，正在“发出前等一下”（还能双击取消）。</summary>
public enum ItemState { Listening, Translating, Done, Skipped, Error, System, Holding }

/// <summary>
/// 对话里的一句话。同一句的“识别中 → 原文 → 译文”在同一张卡片里原地更新，
/// 不再拆成好几行“接收/收到”。
/// </summary>
public sealed class TimelineItem : Observable
{
    private string _source = "";
    private string _tail = "";
    private string _translation = "";
    private string _note = "";
    private ItemState _state;
    private double _opacity = 1;

    public TimelineItem(string channel, long id)
    {
        Channel = channel;
        Id = id;
        Time = DateTime.Now;
    }

    public string Channel { get; }
    /// <summary>属于哪一局（反馈时区分不同局里编号相同的句子）。</summary>
    public string Session { get; init; } = "";
    public long Id { get; }
    public DateTime Time { get; init; }

    public bool IsMe => Channel == "发送";
    public bool IsMate => Channel == "接收";
    public bool IsSystem => !IsMe && !IsMate;

    public string Who => IsMe ? T("我") : IsMate ? (SpeakerName ?? (SpeakerKey != null ? T("队友 {0}", SpeakerKey) : T("队友"))) : T("系统");

    // ---------- 区分队友 ----------

    private string? _speakerKey, _speakerName;

    /// <summary>这句是哪个队友（A / B / C…）；没区分或判断不了为 null。</summary>
    public string? SpeakerKey
    {
        get => _speakerKey;
        set { if (Set(ref _speakerKey, value)) RaiseWho(); }
    }

    /// <summary>用户给这个队友起的名字（只在这一局有效）。</summary>
    public string? SpeakerName
    {
        get => _speakerName;
        set { if (Set(ref _speakerName, value)) RaiseWho(); }
    }

    private void RaiseWho()
    {
        Raise(nameof(Who));
        Raise(nameof(WhoBrush));
        Raise(nameof(WhoSoftBrush));
        Raise(nameof(WhoTagBrush));
        Raise(nameof(WhoTip));
    }

    /// <summary>队友的颜色：A 用原来的琥珀色，之后依次是青、紫、粉、绿、橙。</summary>
    private static readonly System.Windows.Media.Color[] SpeakerColors =
    {
        System.Windows.Media.Color.FromRgb(0xFF, 0xB5, 0x47),
        System.Windows.Media.Color.FromRgb(0x4F, 0xD1, 0xC5),
        System.Windows.Media.Color.FromRgb(0xB1, 0x8C, 0xFF),
        System.Windows.Media.Color.FromRgb(0xFF, 0x7A, 0xC6),
        System.Windows.Media.Color.FromRgb(0x3D, 0xDC, 0x97),
        System.Windows.Media.Color.FromRgb(0xFF, 0x7A, 0x59),
    };

    private static readonly Dictionary<(int, byte), System.Windows.Media.SolidColorBrush> BrushCache = new();

    private static System.Windows.Media.SolidColorBrush BrushFor(System.Windows.Media.Color c, byte alpha)
    {
        lock (BrushCache)
        {
            var key = ((c.R << 16) | (c.G << 8) | c.B, alpha);
            if (!BrushCache.TryGetValue(key, out var b))
            {
                b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, c.R, c.G, c.B));
                b.Freeze();
                BrushCache[key] = b;
            }
            return b;
        }
    }

    private System.Windows.Media.Color WhoColor => IsMe
        ? System.Windows.Media.Color.FromRgb(0x38, 0xC6, 0xF4)
        : SpeakerColors[SpeakerKey != null ? GVT.Core.Speakers.SpeakerTracker.IndexOf(SpeakerKey) % SpeakerColors.Length : 0];

    /// <summary>名字标签的文字颜色（我=青蓝，队友按 A/B/C 各一种颜色）。</summary>
    public System.Windows.Media.SolidColorBrush WhoBrush => BrushFor(WhoColor, 0xFF);
    public System.Windows.Media.SolidColorBrush WhoSoftBrush => BrushFor(WhoColor, 0x1A);
    /// <summary>浮窗里名字标签的底色（略深一点，游戏画面上更显眼）。</summary>
    public System.Windows.Media.SolidColorBrush WhoTagBrush => BrushFor(WhoColor, 0x33);
    public string? WhoTip => IsMate && SpeakerKey != null ? T("点击给这个队友改名，或者改正这句是谁说的") : null;
    public string Route => IsRaw || IsHeard ? T("原声") : IsMe || IsMate ? GVT.Core.Language.Lang.Route(Languages) : "";

    private string _languages = "";
    /// <summary>“zh&gt;en”：这句从哪种语言到哪种。</summary>
    public string Languages { get => _languages; set { if (Set(ref _languages, value)) { Raise(nameof(Route)); RaiseCultures(); } } }
    public string TimeText => Time.ToString("HH:mm:ss");

    private bool _isRaw;
    /// <summary>按住说原声发出的一段：没有译文，大字是识别出的中文。</summary>
    public bool IsRaw
    {
        get => _isRaw;
        set { if (Set(ref _isRaw, value)) { RaiseTexts(); Raise(nameof(Route)); Raise(nameof(PlayTip)); } }
    }

    private bool _isHeard;
    /// <summary>设置里选了不翻译（说的和要听的是同一种语言）：队友听到 / 我听到的就是原声，这里只记录原话。</summary>
    public bool IsHeard
    {
        get => _isHeard;
        set { if (Set(ref _isHeard, value)) { RaiseTexts(); Raise(nameof(Route)); Raise(nameof(PlayTip)); } }
    }

    public string Source { get => _source; set { if (Set(ref _source, value)) RaiseTexts(); } }
    /// <summary>识别中：还没确认、可能还会变的尾巴（淡色跟在 Source 后面）。</summary>
    public string Tail { get => _tail; set { if (Set(ref _tail, value)) RaiseTexts(); } }
    public string Translation { get => _translation; set { if (Set(ref _translation, value)) RaiseTexts(); } }

    private string _draft = "", _draftTail = "";

    /// <summary>队友还没说完时的草稿译文：稳定部分和可能还会变的尾巴。正式译文出来后不再显示。</summary>
    public void SetDraft(string stable, string tail)
    {
        _draft = stable;
        _draftTail = tail;
        RaiseTexts();
    }

    private bool HasDraft => string.IsNullOrEmpty(Translation) && State is ItemState.Listening or ItemState.Translating && _draft.Length + _draftTail.Length > 0;
    public string Note { get => _note; set { if (Set(ref _note, value)) RaiseTexts(); } }
    public ItemState State { get => _state; set { if (Set(ref _state, value)) RaiseTexts(); } }

    private float[]? _audio;
    private bool _isPlaying;

    /// <summary>这句话的合成语音（我：队友听到的英文；队友：我听到的中文），用于在本机重听。</summary>
    public float[]? Audio { get => _audio; set { _audio = value; Raise(); Raise(nameof(HasAudio)); Raise(nameof(PlayTip)); } }
    public int AudioRate { get; set; } = 48000;
    public bool HasAudio => _audio is { Length: > 0 } || CanSynthesize || RecordingPath != null;

    /// <summary>
    /// 从历史记录打开的句子。当时的合成语音没有保存：我说的有译文时，重听时用现在的音色把译文重新合成一遍（队友听到的英文）；
    /// 其他句子播当时的原声录音。
    /// </summary>
    public bool IsHistory { get; init; }
    /// <summary>历史记录里这句当时的原声录音（16 kHz）。</summary>
    public string? RecordingPath { get; init; }
    public bool CanSynthesize => IsHistory && IsMe && _audio == null && !string.IsNullOrWhiteSpace(Translation);
    public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }
    public string PlayTip => _audio == null && !CanSynthesize && RecordingPath != null ? T("在耳机里重听当时的原声录音")
        : IsRaw ? T("在耳机里听刚才发给队友的原声（不会再发出去）")
        : IsMe ? T("在耳机里听队友听到的译音（不会再发出去）") : T("在耳机里重听这句播报");

    /// <summary>浮窗淡出用。</summary>
    public double Opacity { get => _opacity; set => Set(ref _opacity, value); }

    /// <summary>大字：有译文显示译文（这才是对方听到 / 我听到的内容），其次是草稿译文，否则显示正在识别的原文。</summary>
    public string Primary => !string.IsNullOrEmpty(Translation) ? Translation
        : IsSystem ? Note
        : HasDraft ? _draft
        : !string.IsNullOrEmpty(Source) ? Source
        : string.IsNullOrEmpty(PendingTail) ? "…" : "";

    /// <summary>大字后面淡色显示的部分：草稿译文里还会变的尾巴，或正在听、还没确认的文字。</summary>
    public string PendingTail => HasDraft ? _draftTail
        : State == ItemState.Listening && string.IsNullOrEmpty(Translation) && !IsSystem ? _tail : "";

    /// <summary>小字：原文。</summary>
    public string Secondary => !string.IsNullOrEmpty(Translation) ? Source : HasDraft ? Source + _tail : "";

    public bool HasSecondary => !string.IsNullOrEmpty(Secondary);

    // 中文和日语共用汉字但字形不同：大字、小字各按自己的语种选字体（系统提示跟界面语言）
    public XmlLanguage PrimaryCulture => IsSystem ? UiCulture.Of(Loc.Instance.Language) : CultureOf(string.IsNullOrEmpty(Translation) && !HasDraft ? 0 : 1);
    public XmlLanguage SecondaryCulture => CultureOf(0);

    /// <param name="side">“zh&gt;en”里的第几个：0 原话，1 译文。</param>
    private XmlLanguage CultureOf(int side)
    {
        var parts = Languages.Split('>');
        return UiCulture.Of(side < parts.Length ? parts[side] : parts[0]);
    }

    private void RaiseCultures()
    {
        Raise(nameof(PrimaryCulture));
        Raise(nameof(SecondaryCulture));
    }

    public string StateText => State switch
    {
        ItemState.Listening => T("正在听"),
        ItemState.Translating => IsRaw ? T("识别中") : T("翻译中"),
        ItemState.Holding => HoldText,
        ItemState.Done => IsRaw ? T("原声已发") : IsHeard ? T("原声") : IsMe ? T("已发给队友") : T("已播报"),
        ItemState.Skipped => string.IsNullOrEmpty(Note) ? T("已跳过") : Note,
        ItemState.Error => string.IsNullOrEmpty(Note) ? T("失败") : Note,
        _ => "",
    };

    public bool IsBusy => State is ItemState.Listening or ItemState.Translating or ItemState.Holding;

    /// <summary>“发出前等一下”结束的时刻（null = 声音还没准备好，时间还没开始算）。</summary>
    public DateTime? HoldUntil { get => _holdUntil; set { _holdUntil = value; RaiseTexts(); } }
    private DateTime? _holdUntil;

    /// <summary>怎么取消（主界面按当前快捷键设置，如“双击鼠标前侧键取消”）；空 = 不提示。</summary>
    public static string CancelHint { get; set; } = "";

    private string HoldText
    {
        get
        {
            var hint = string.IsNullOrEmpty(CancelHint) ? "" : " · " + CancelHint;
            if (HoldUntil is not DateTime until) return T("即将发出") + hint;
            var left = Math.Max(0, (until - DateTime.Now).TotalSeconds);
            return T("{0} 秒后发出", left.ToString("0.0")) + hint;
        }
    }

    /// <summary>倒计时刷新。</summary>
    public void TickHold() => Raise(nameof(StateText));
    public bool IsFaded => State is ItemState.Skipped;
    public bool IsError => State is ItemState.Error;

    private bool _askedYou;
    /// <summary>队友这句在找我（叫名字、问我、请我帮忙），卡片和浮窗高亮。</summary>
    public bool AskedYou { get => _askedYou; set => Set(ref _askedYou, value); }

    private bool _hasFeedback;
    /// <summary>这句已经反馈过（卡片上一直显示“已反馈”）。</summary>
    public bool HasFeedback { get => _hasFeedback; set { if (Set(ref _hasFeedback, value)) Raise(nameof(FeedbackText)); } }
    public string FeedbackText => HasFeedback ? T("已反馈") : T("反馈");

    /// <summary>界面语言切换后重新取一遍显示文字。</summary>
    public void RefreshLanguage()
    {
        RaiseTexts();
        RaiseWho();
        Raise(nameof(Route));
        Raise(nameof(PlayTip));
        Raise(nameof(FeedbackText));
    }

    private void RaiseTexts()
    {
        Raise(nameof(Primary));
        Raise(nameof(PendingTail));
        Raise(nameof(Secondary));
        RaiseCultures();
        Raise(nameof(HasSecondary));
        Raise(nameof(StateText));
        Raise(nameof(IsBusy));
        Raise(nameof(IsFaded));
        Raise(nameof(IsError));
    }
}

/// <summary>把引擎的字幕事件整理成按句子组织的对话列表（主界面）和最近几句（浮窗）。必须在 UI 线程调用。</summary>
public sealed class TimelineStore
{
    private readonly Dictionary<(string, long), TimelineItem> _index = new();

    public ObservableCollection<TimelineItem> Items { get; } = new();
    public ObservableCollection<TimelineItem> Recent { get; } = new();
    public int RecentMax { get; set; } = 4;
    public int MaxItems { get; set; } = 300;

    /// <summary>设置里的发送 / 接收语种（“zh&gt;en”），新句子先按它标方向。</summary>
    public string SendLanguages { get; set; } = "zh>en";
    public string ReceiveLanguages { get; set; } = "en>zh";

    public event Action<TimelineItem>? Added;

    public void Apply(SubtitleEvent e)
    {
        if (e.UtteranceId <= 0 || e.Channel is not ("发送" or "接收"))
        {
            // 系统提示 / 取消提示 / 重播提示
            if (e.Kind == SubtitleKind.Info && e.Text.StartsWith(T("已取消"))) return; // 取消由对应卡片状态体现
            var sys = new TimelineItem(e.Channel is "发送" or "接收" ? e.Channel + "·提示" : "系统", 0)
            {
                Note = e.Text,
                State = e.Kind == SubtitleKind.Error ? ItemState.Error : ItemState.System,
            };
            Add(sys);
            return;
        }

        var key = (e.Channel, e.UtteranceId);
        if (!_index.TryGetValue(key, out var item))
        {
            // 迟到的草稿（那句已经被清掉了）不要再造出一张卡片
            if (e.Kind == SubtitleKind.Draft) return;
            item = new TimelineItem(e.Channel, e.UtteranceId) { Session = Session, Languages = e.Channel == "发送" ? SendLanguages : ReceiveLanguages };
            _index[key] = item;
            Add(item);
        }

        switch (e.Kind)
        {
            case SubtitleKind.Partial:
                if (item.State is ItemState.Listening) { item.Source = e.Text; item.Tail = e.Tail; }
                break;
            case SubtitleKind.Draft:
                item.SetDraft(e.Text, e.Tail);
                break;
            case SubtitleKind.Source:
                item.Source = e.Text;
                item.Tail = "";
                if (item.State == ItemState.Listening) item.State = ItemState.Translating;
                break;
            case SubtitleKind.Translation:
                item.Translation = e.Text;
                if (e.Languages != "") item.Languages = e.Languages;
                item.AskedYou = e.AskedYou;
                // 设了“发出前等一下”：先显示“即将发出”，开始播了才算发给队友
                item.State = e.HoldMs > 0 ? ItemState.Holding : ItemState.Done;
                break;
            case SubtitleKind.Holding:
                if (item.State is ItemState.Holding or ItemState.Translating)
                {
                    item.State = ItemState.Holding;
                    item.HoldUntil = e.At.AddMilliseconds(e.HoldMs);
                    StartHoldTimer();
                }
                break;
            case SubtitleKind.Playing:
                if (item.State is ItemState.Holding or ItemState.Translating) item.State = ItemState.Done;
                break;
            case SubtitleKind.Dropped:
            case SubtitleKind.Info:
                item.Note = e.Text;
                item.State = ItemState.Skipped;
                break;
            case SubtitleKind.Heard:
                item.IsHeard = true;
                item.Source = e.Text;
                item.Tail = "";
                item.State = ItemState.Done;
                break;
            case SubtitleKind.Raw:
                item.IsRaw = true;
                item.Source = e.Text;
                item.State = e.Pending ? ItemState.Translating : ItemState.Done;
                break;
            case SubtitleKind.Speaker:
                item.SpeakerKey = e.Text;
                item.SpeakerName = _speakerNames.TryGetValue((Session, e.Text), out var n) ? n : null;
                break;
            case SubtitleKind.Error:
                item.Note = e.Text;
                item.State = ItemState.Error;
                break;
        }
    }

    private System.Windows.Threading.DispatcherTimer? _holdTimer;

    /// <summary>有句子在“发出前等一下”时每 100 ms 刷新倒计时，没有了就停。</summary>
    private void StartHoldTimer()
    {
        _holdTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(100), System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
        {
            bool any = false;
            foreach (var i in Recent.Concat(Items.Skip(Math.Max(0, Items.Count - 8))).Distinct())
                if (i.State == ItemState.Holding) { i.TickHold(); any = true; }
            if (!any) _holdTimer!.Stop();
        }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        _holdTimer.Start();
    }

    // ---------- 区分队友：改名、改归属、合并（只影响界面上的标注；改归属 / 合并另外要告诉引擎） ----------

    private readonly Dictionary<(string Session, string Key), string> _speakerNames = new();

    public string? SpeakerName(string session, string key) => _speakerNames.TryGetValue((session, key), out var n) ? n : null;

    /// <summary>给某一局的某个队友改名（空 = 恢复成“队友 A”）。</summary>
    public void RenameSpeaker(string session, string key, string? name)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (name == null) _speakerNames.Remove((session, key)); else _speakerNames[(session, key)] = name;
        foreach (var i in Items.Where(i => i.IsMate && i.Session == session && i.SpeakerKey == key)) i.SpeakerName = name;
    }

    /// <summary>把一句改成另一个队友的。</summary>
    public void SetSpeaker(TimelineItem item, string key)
    {
        item.SpeakerKey = key;
        item.SpeakerName = SpeakerName(item.Session, key);
    }

    /// <summary>把队友 from 的所有句子都算到 into 名下。</summary>
    public void MergeSpeakers(string session, string from, string into)
    {
        foreach (var i in Items.Where(i => i.IsMate && i.Session == session && i.SpeakerKey == from)) SetSpeaker(i, into);
        _speakerNames.Remove((session, from));
    }

    /// <summary>这一局出现过的队友（按标签排序）。</summary>
    public List<string> SpeakersIn(string session)
        => Items.Where(i => i.IsMate && i.Session == session && i.SpeakerKey != null).Select(i => i.SpeakerKey!).Distinct().OrderBy(k => k).ToList();

    /// <summary>只给最近这么多句保留音频，控制内存（每句约 0.5–1 MB）。</summary>
    public int MaxAudioItems { get; set; } = 60;

    public void AttachAudio(string channel, long id, float[] audio, int rate)
    {
        if (!_index.TryGetValue((channel, id), out var item)) return;
        item.AudioRate = rate;
        item.Audio = audio;
        var withAudio = Items.Where(i => i.HasAudio).ToList();
        foreach (var old in withAudio.Take(Math.Max(0, withAudio.Count - MaxAudioItems))) old.Audio = null;
    }

    /// <summary>识别结果为空等被静默丢弃的句子：卡片停在“正在听”，需要清理。</summary>
    public void Complete(string channel, long id, string outcome)
    {
        if (!_index.TryGetValue((channel, id), out var item)) return;
        if (item.State is ItemState.Listening or ItemState.Translating or ItemState.Holding)
        {
            if (outcome is "empty" or "empty-translation") { Remove(item); return; }
            if (outcome is "cancelled" or "取消本句" or "停止" or "通道已关闭") { item.Note = T("已取消"); item.State = ItemState.Skipped; }
        }
    }

    /// <summary>当前这一局的标识（反馈用）。每次点开始换一个，旧卡片保留但不再接收新字幕（新一局的句子编号会从 1 重新开始）。</summary>
    public string Session { get; private set; } = "";

    public void NewSession(string session)
    {
        Session = session;
        _index.Clear();
    }

    /// <summary>换成以前某一局的记录（不进浮窗，也不受条数上限限制）。</summary>
    public void ShowHistory(IReadOnlyList<TimelineItem> items)
    {
        Clear();
        foreach (var i in items) Items.Add(i);
    }

    public void Clear()
    {
        Items.Clear();
        Recent.Clear();
        _index.Clear();
    }

    public void Remove(TimelineItem item)
    {
        Items.Remove(item);
        Recent.Remove(item);
        _index.Remove((item.Channel, item.Id));
    }

    private void Add(TimelineItem item)
    {
        Items.Add(item);
        while (Items.Count > MaxItems)
        {
            var old = Items[0];
            Items.RemoveAt(0);
            _index.Remove((old.Channel, old.Id));
        }
        Recent.Add(item);
        while (Recent.Count > RecentMax) Recent.RemoveAt(0);
        Added?.Invoke(item);
    }
}
