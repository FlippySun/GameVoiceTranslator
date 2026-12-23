using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>通道状态点：未运行 / 待机 / 忙（听、翻、播）/ 原声直通。</summary>
public enum DotState { Off, Idle, Busy, Warn }

/// <summary>控制台页：开始按钮、开关、两条通道、对话记录。</summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly EngineHost _host;
    private readonly TimelineStore _timeline;
    private readonly List<double> _sendLat = new(), _recvLat = new();

    public HomeViewModel(AppServices services, EngineHost host, TimelineStore timeline) : base(services)
    {
        _host = host;
        _timeline = timeline;
        timeline.Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(TimelineEmpty));
        Loading = true;
        var c = S.Config;
        SendOn = c.Send.Enabled;
        ReceiveOn = c.Receive.Enabled;
        ListenMode = c.Receive.ListenMode;
        Loading = false;
        SendStage = RecvStage = T("未运行");
        UpdatePackLabel();
        Refresh();
    }

    public event Action? PowerRequested;
    public event Action? ExtendBudgetRequested;
    public event Action? TermsRequested;
    public event Action? HistoryRequested;
    public event Action<TimelineItem>? PlayRequested;
    public event Action<TimelineItem>? FeedbackRequested;
    public event Action<TimelineItem>? SpeakerRequested;
    /// <summary>两个音量条的新读数（麦克风、队友声音，dB）。</summary>
    public event Action<float, float>? LevelsPushed;

    public ObservableCollection<TimelineItem> Items => _timeline.Items;
    public bool TimelineEmpty => Items.Count == 0;

    // ---------- 主卡片 ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideStatus))]
    private bool _running;
    [ObservableProperty] private string _heroTitle = "";
    [ObservableProperty] private string _heroPackText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string _warning = "";
    [ObservableProperty] private bool _showExtendBudget;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public string SideStatus => Running ? T("翻译运行中") : T("未运行");

    [ObservableProperty] private bool _sendOn;
    [ObservableProperty] private bool _receiveOn;
    [ObservableProperty] private ReceiveListenMode _listenMode;
    [ObservableProperty] private string _sendKeyText = "";
    [ObservableProperty] private string _receiveKeyText = "";
    [ObservableProperty] private string _listenTip = "";

    // ---------- 两条通道 ----------

    [ObservableProperty] private string _sendSub = "";
    [ObservableProperty] private string _recvSub = "";
    [ObservableProperty] private string _sendHint = "";
    [ObservableProperty] private string _recvHint = "";
    [ObservableProperty] private string _sendStage = "";
    [ObservableProperty] private string _recvStage = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SendBusy))]
    private DotState _sendDot;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecvBusy))]
    private DotState _recvDot;
    [ObservableProperty] private string _sendLatency = "—";
    [ObservableProperty] private string _recvLatency = "—";

    public bool SendBusy => SendDot is DotState.Busy or DotState.Warn;
    public bool RecvBusy => RecvDot is DotState.Busy or DotState.Warn;

    /// <summary>开始 / 停止、音色、快捷键变了之后，把控制台上的文字重新生成一遍。</summary>
    public void Refresh()
    {
        var c = S.Config;
        var h = c.Hotkeys;
        Running = _host.Engine?.Running == true;
        UpdateCancelHint();
        HeroTitle = Running ? T("翻译进行中") : T("准备就绪");
        var send = VoiceCatalog.Find(c.Send.Voice)?.DisplayName ?? c.Send.Voice;
        var recv = VoiceCatalog.Find(c.Receive.Voice)?.DisplayName ?? c.Receive.Voice;
        SendSub = T("中文 → 英文 · {0}", send);
        RecvSub = T("英文 → 中文 · {0}", recv);
        SendHint = (c.Send.Gate == GateMode.PushToTalk ? T("按住 {0} 说话", KeyNames.Of(h.PushToTalk)) : T("语音激活：直接说话"))
            + (string.IsNullOrEmpty(h.HoldRawVoice) ? "" : " · " + T("按住 {0} 说原声", KeyNames.Of(h.HoldRawVoice)));
        RecvHint = T("按住 {0} 临时听原声", KeyNames.Of(h.HoldOriginal));
        ListenTip = T("译音为主：队友原声压低。\n原声 + 译音：保留原声音量，播报时略微压低。\n")
            + T("按住 {0} 可临时只听原声。", KeyNames.Of(h.HoldOriginal));
        SendKeyText = string.IsNullOrEmpty(h.ToggleSend) ? "" : "  " + KeyNames.Of(h.ToggleSend);
        ReceiveKeyText = string.IsNullOrEmpty(h.ToggleReceive) ? "" : "  " + KeyNames.Of(h.ToggleReceive);
        ShowExtendBudget = _host.Engine?.BudgetPaused == true;
        OnPropertyChanged(nameof(SideStatus));
    }

    /// <summary>“即将发出”的卡片上提示怎么取消。</summary>
    private void UpdateCancelHint()
    {
        var c = S.Config;
        var h = c.Hotkeys;
        TimelineItem.CancelHint = c.Send.DoubleTapCancel && c.Send.Gate == GateMode.PushToTalk && !string.IsNullOrEmpty(h.PushToTalk)
            ? T("双击{0}取消", KeyNames.Of(h.PushToTalk))
            : !string.IsNullOrEmpty(h.CancelSentence) ? T("按 {0} 取消", KeyNames.Of(h.CancelSentence)) : "";
    }

    public void UpdatePackLabel() => HeroPackText = T("术语：{0}", T(S.Terms.Current.PackName));

    /// <summary>每 50 毫秒按引擎状态刷新一次（null 或没在运行 = 未运行）。</summary>
    public void RefreshStatus(EngineStatus? s)
    {
        var engine = _host.Engine;
        if (s == null || !s.Running || engine == null)
        {
            SendStage = RecvStage = T("未运行");
            SendDot = RecvDot = DotState.Off;
            LevelsPushed?.Invoke(-120, -120);
            return;
        }
        SetStage(s.PttDown ? ChannelStage.Listening : s.SendStage, s.SendEnabled, out var sendText, out var sendDot);
        SetStage(s.ReceiveStage, s.ReceiveEnabled, out var recvText, out var recvDot);
        if (s.PttDown) sendText = T("录音中");
        if (s.HoldOriginal) recvText = T("正在听原声");
        if (s.RawVoice) { sendText = T("原声直通"); sendDot = DotState.Warn; }
        (SendStage, SendDot, RecvStage, RecvDot) = (sendText, sendDot, recvText, recvDot);
        LevelsPushed?.Invoke(s.MicDb, s.SourceDb);
        Loading = true;
        SendOn = engine.SendOn;
        ReceiveOn = engine.ReceiveOn;
        Loading = false;
        Warning = s.Warning ?? "";
        ShowExtendBudget = engine.BudgetPaused;
    }

    private static void SetStage(ChannelStage stage, bool enabled, out string text, out DotState dot)
    {
        text = !enabled ? T("已关闭") : stage switch
        {
            ChannelStage.Idle => T("待机"),
            ChannelStage.Listening => T("正在听"),
            ChannelStage.Processing => T("翻译中"),
            ChannelStage.Speaking => T("正在播放"),
            ChannelStage.Error => T("出错"),
            _ => T("已关闭"),
        };
        bool busy = enabled && stage is ChannelStage.Listening or ChannelStage.Processing or ChannelStage.Speaking;
        dot = !enabled ? DotState.Off : busy ? DotState.Busy : DotState.Idle;
    }

    /// <summary>一句出完结果：卡片下面显示这句和最近 50 句的平均延迟。</summary>
    public void AddLatency(LatencyRecord r)
    {
        if (r.Outcome != "done" || r.EndToPlayMs == null) return;
        var list = r.Channel == "发送" ? _sendLat : _recvLat;
        list.Add(r.EndToPlayMs.Value);
        if (list.Count > 50) list.RemoveAt(0);
        var text = T("上一句 {0}s · 平均 {1}s", (r.EndToPlayMs.Value / 1000).ToString("F2"), (list.Average() / 1000).ToString("F2"));
        if (r.Channel == "发送") SendLatency = text; else RecvLatency = text;
    }

    partial void OnSendOnChanged(bool value)
    {
        if (Loading) return;
        var e = _host.Engine;
        if (e?.Send != null) { if (e.SendOn != value) e.ToggleSend(); }
        else { S.Config.Send.Enabled = value; S.SaveConfig(); }
    }

    partial void OnReceiveOnChanged(bool value)
    {
        if (Loading) return;
        var e = _host.Engine;
        if (e?.Receive != null) { if (e.ReceiveOn != value) e.ToggleReceive(); }
        else { S.Config.Receive.Enabled = value; S.SaveConfig(); }
    }

    partial void OnListenModeChanged(ReceiveListenMode value)
    {
        if (Loading) return;
        S.Config.Receive.ListenMode = value;
        _host.Engine?.SetListenMode(value);
        S.Config.Save();
    }

    [RelayCommand] private void Power() => PowerRequested?.Invoke();
    [RelayCommand] private void ExtendBudget() => ExtendBudgetRequested?.Invoke();
    [RelayCommand] private void OpenTerms() => TermsRequested?.Invoke();
    [RelayCommand] private void History() => HistoryRequested?.Invoke();
    [RelayCommand] private void ClearTimeline() { ClipPlayer.Stop(); _timeline.Clear(); }
    [RelayCommand] private void Play(TimelineItem item) => PlayRequested?.Invoke(item);
    [RelayCommand] private void Feedback(TimelineItem item) => FeedbackRequested?.Invoke(item);
    public void PickSpeaker(TimelineItem item) => SpeakerRequested?.Invoke(item);

    public override void RefreshLanguage()
    {
        foreach (var item in Items) item.RefreshLanguage();
        UpdatePackLabel();
        Refresh();
    }
}
