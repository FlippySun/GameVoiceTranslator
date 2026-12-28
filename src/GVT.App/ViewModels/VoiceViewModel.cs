using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Language;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>音色下拉框的一项（显示名字）。</summary>
public sealed record VoiceChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>“不同队友用不同的音色”里的一个队友。</summary>
public sealed class SpeakerVoiceSlot(string labelKey, Brush color) : Observable
{
    private IReadOnlyList<VoiceChoice> _choices = Array.Empty<VoiceChoice>();
    private VoiceChoice? _selected;

    /// <summary>“队友 A”等（按当前界面语言）。</summary>
    public string Label => T(labelKey);
    public void RefreshLanguage() => Raise(nameof(Label));
    public Brush Color { get; } = color;
    public IReadOnlyList<VoiceChoice> Choices { get => _choices; set => Set(ref _choices, value); }
    public VoiceChoice? Selected { get => _selected; set { if (Set(ref _selected, value)) Changed?.Invoke(this); } }
    public event Action<SpeakerVoiceSlot>? Changed;
}

/// <summary>声音页：队友听到的声音 / 我听到的声音（按设置的语种列出）、说话风格、语速、自定义风格、设计音色、播报提醒、不同队友不同音色、个人音色。</summary>
public sealed partial class VoiceViewModel : PageViewModel
{
    private readonly Action _applied;

    /// <param name="applied">音色设置改了之后（主窗口让正在运行的翻译下一句生效、刷新控制台）。</param>
    public VoiceViewModel(AppServices services, Action applied) : base(services)
    {
        _applied = applied;
        string[] labels = { "队友 A", "队友 B", "队友 C", "队友 D" };
        string[] colors = { "#FFB547", "#4FD1C5", "#B18CFF", "#FF7AC6" };
        Speakers = labels.Select((l, i) => new SpeakerVoiceSlot(l, (Brush)new BrushConverter().ConvertFromString(colors[i])!)).ToList();
        foreach (var s in Speakers) s.Changed += OnSpeakerVoiceChanged;
        Clone = new CloneViewModel(services, this);
        Load();
    }

    public CloneViewModel Clone { get; }
    public IReadOnlyList<SpeakerVoiceSlot> Speakers { get; }

    [ObservableProperty] private IReadOnlyList<VoiceInfo> _sendVoices = Array.Empty<VoiceInfo>();
    [ObservableProperty] private IReadOnlyList<VoiceInfo> _recvVoices = Array.Empty<VoiceInfo>();
    [ObservableProperty] private VoiceInfo? _sendVoice;
    [ObservableProperty] private VoiceInfo? _recvVoice;

    /// <summary>发给队友的语言、我听的语言。</summary>
    public string SendLanguage => S.Config.Languages.Send;
    public string HearLanguage => S.Config.Languages.Hear;
    private static string NameOf(string language) => T(Lang.Get(language).Name);
    public string SendTabText => T("队友听到的{0}声音", NameOf(SendLanguage));
    public string RecvTabText => T("我听到的{0}声音", NameOf(HearLanguage));
    public string DesignTitle => T("用一句话设计新的{0}声音", NameOf(SendLanguage));
    /// <summary>设计的音色只支持中文和英文。</summary>
    public bool CanDesign => SendLanguage is Lang.En or Lang.Zh;
    /// <summary>发给队友的就是我说的语言：直接发原声，下面的声音暂时用不上。</summary>
    public bool SendsOriginal => S.Config.Languages.SendsOriginalVoice;    [ObservableProperty] private VoiceStyle _sendStyle;
    [ObservableProperty] private VoiceStyle _recvStyle;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(SendRateText))] private double _sendRate;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(RecvRateText))] private double _recvRate;
    [ObservableProperty] private string _sendInstruction = "";
    [ObservableProperty] private string _designPrompt = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(DesignButtonText))] private bool _designing;
    [ObservableProperty] private bool _perSpeaker;
    [ObservableProperty] private bool _urgentTone;
    [ObservableProperty] private bool _emotion;
    [ObservableProperty] private bool _catchUp;
    [ObservableProperty] private bool _askedAlert;
    /// <summary>页面上的两个标签：队友听到的声音 / 我听到的声音。</summary>
    [ObservableProperty] private bool _showReceive;

    public string SendRateText => $"{SendRate:F2}×";
    public string RecvRateText => $"{RecvRate:F2}×";
    public string DesignButtonText => Designing ? T("生成中…") : T("生成新音色");

    /// <summary>从配置重新填一遍（音色列表变了、换了界面语言时也调用）。</summary>
    public void Load()
    {
        Loading = true;
        var c = S.Config;
        if (VoiceCatalog.Find(c.Send.Voice)?.IsClone == true) c.Send.CloneVoice = c.Send.Voice; // 记住用的是个人音色的哪一版
        string send = SendLanguage, hear = HearLanguage;
        SendVoices = VoiceCatalog.SendCards(c.Send, send).ToList();
        RecvVoices = hear == Lang.Zh ? VoiceCatalog.Chinese.ToList() : VoiceCatalog.ReceiveCards(hear).ToList();
        SendVoice = SendVoices.FirstOrDefault(v => v.Id == c.Send.VoiceFor(send));
        RecvVoice = RecvVoices.FirstOrDefault(v => v.Id == c.Receive.VoiceFor(hear));
        SendStyle = c.Send.Style;
        RecvStyle = c.Receive.Style;
        SendRate = c.Send.TtsRate;
        RecvRate = c.Receive.TtsRate;
        SendInstruction = c.Send.CustomInstruction;
        PerSpeaker = c.Receive.PerSpeakerVoices;
        UrgentTone = c.Send.UrgentTone;
        Emotion = c.Send.Emotion;
        CatchUp = c.Receive.SpeedUpWhenBehind;
        AskedAlert = c.Receive.AlertWhenAsked;
        var choices = VoiceCatalog.ReceiveCards(hear).Where(v => !v.Name.Contains("旧版"))
            .Select(v => new VoiceChoice(v.Id, $"{v.DisplayName} · {v.DisplayDescription}")).ToList();
        var assigned = c.Receive.SpeakerVoicesFor(hear);
        for (int i = 0; i < Speakers.Count; i++)
        {
            Speakers[i].Choices = choices;
            var id = i < assigned.Count ? assigned[i] : null;
            Speakers[i].Selected = choices.FirstOrDefault(x => x.Id == id) ?? choices.ElementAtOrDefault(i);
        }
        Loading = false;
        foreach (var name in new[] { nameof(SendLanguage), nameof(HearLanguage), nameof(SendTabText), nameof(RecvTabText), nameof(DesignTitle), nameof(CanDesign), nameof(SendsOriginal) })
            OnPropertyChanged(name);
        Clone.Refresh();
    }

    public override void RefreshLanguage()
    {
        Load();
        OnPropertyChanged(nameof(DesignButtonText));
        foreach (var s in Speakers) s.RefreshLanguage();
        Clone.RefreshLanguage();
    }

    private void Apply()
    {
        if (Loading) return;
        S.SaveConfig();
        _applied();
    }

    partial void OnSendVoiceChanged(VoiceInfo? value)
    {
        if (Loading || value == null) return;
        if (value.IsClone) S.Config.Send.CloneVoice = value.Id;
        S.Config.Send.SetVoice(SendLanguage, value.Id);
        Apply();
        Clone.Refresh(); // 下方“个人音色”板块的提示跟着当前声音走
    }
    partial void OnRecvVoiceChanged(VoiceInfo? value) { if (!Loading && value != null) { S.Config.Receive.SetVoice(HearLanguage, value.Id); Apply(); } }
    partial void OnSendStyleChanged(VoiceStyle value) { if (!Loading) { S.Config.Send.Style = value; Apply(); } }
    partial void OnRecvStyleChanged(VoiceStyle value) { if (!Loading) { S.Config.Receive.Style = value; Apply(); } }
    partial void OnSendRateChanged(double value) { if (!Loading) { S.Config.Send.TtsRate = Math.Round(value, 2); Apply(); } }
    partial void OnRecvRateChanged(double value) { if (!Loading) { S.Config.Receive.TtsRate = Math.Round(value, 2); Apply(); } }

    /// <summary>自定义风格：输入框失去焦点时提交。</summary>
    partial void OnSendInstructionChanged(string value) { if (!Loading) { S.Config.Send.CustomInstruction = value.Trim(); Apply(); } }

    partial void OnUrgentToneChanged(bool value) { if (!Loading) { S.Config.Send.UrgentTone = value; Apply(); } }
    partial void OnEmotionChanged(bool value) { if (!Loading) { S.Config.Send.Emotion = value; Apply(); } }
    partial void OnCatchUpChanged(bool value) { if (!Loading) { S.Config.Receive.SpeedUpWhenBehind = value; Apply(); } }
    partial void OnAskedAlertChanged(bool value) { if (!Loading) { S.Config.Receive.AlertWhenAsked = value; Apply(); } }

    partial void OnPerSpeakerChanged(bool value)
    {
        if (Loading) return;
        S.Config.Receive.PerSpeakerVoices = value;
        SaveSpeakerVoices();
        if (value && !S.Config.Receive.SpeakerId) S.Shell.Toast(T("还需要在“设备与接入”里打开“区分不同队友”"));
    }

    private void OnSpeakerVoiceChanged(SpeakerVoiceSlot slot)
    {
        if (Loading) return;
        SaveSpeakerVoices();
        if (slot.Selected is { } v) _ = PlayAsync(ReceiveTts(v.Id), VoicePreview.SampleFor(HearLanguage));
    }

    private void SaveSpeakerVoices()
    {
        S.Config.Receive.SetSpeakerVoices(HearLanguage, Speakers.Select(s => s.Selected?.Id ?? "").ToList());
        S.SaveConfig();
    }

    // ---------- 试听 ----------

    internal TtsVoice SendTts(string voiceId) => VoiceCatalog.Resolve(voiceId, S.Config.Send.TtsRate, S.Config.Send.Style, S.Config.Send.CustomInstruction, S.Config.DashScope.TtsModel, SendLanguage);
    private TtsVoice ReceiveTts(string voiceId) => VoiceCatalog.Resolve(voiceId, S.Config.Receive.TtsRate, S.Config.Receive.Style, S.Config.Receive.CustomInstruction, S.Config.DashScope.TtsModel, HearLanguage);
    private static string StyleName(VoiceStyle s) => s switch { VoiceStyle.Callout => T("冷静报点"), VoiceStyle.Standard => T("标准"), _ => T("开黑口语") };

    [RelayCommand]
    private async Task Preview(VoiceInfo? v)
    {
        if (v == null) return;
        bool receive = ShowReceive;
        var tts = receive ? ReceiveTts(v.Id) : SendTts(v.Id);
        // 个人音色不带说话风格，提示里带上是哪一版
        S.Shell.Toast(v.IsClone
            ? T("试听 {0}", VoiceCatalog.Find(v.Id)?.DisplayName ?? T(v.Name))
            : T("试听 {0} · {1}", T(v.Name), tts.Instruction != null ? StyleName(receive ? S.Config.Receive.Style : S.Config.Send.Style) : T("标准")));
        await PlayAsync(tts, VoicePreview.SampleFor(receive ? HearLanguage : SendLanguage));
    }

    internal async Task PlayAsync(TtsVoice tts, string text)
    {
        var key = SecretStore.GetApiKey();
        if (key == null) { S.Shell.Toast(T("请先保存 API Key")); return; }
        try { await VoicePreview.PlayAsync(S.Config, key, tts, text); }
        catch (Exception ex) { S.Shell.Toast(T("试听失败：") + ex.Message); }
    }

    // ---------- 设计音色 ----------

    [RelayCommand]
    private async Task Design()
    {
        var prompt = DesignPrompt.Trim();
        if (prompt.Length < 6) { S.Shell.Toast(T("先写一句声音描述")); return; }
        var key = SecretStore.GetApiKey();
        if (key == null) { S.Shell.Toast(T("请先保存 API Key")); return; }
        Designing = true;
        try
        {
            var custom = new VoiceCustomization(S.Config.DashScope, key);
            var prefix = "c" + Guid.NewGuid().ToString("N")[..6];
            var language = SendLanguage;
            var r = await custom.DesignAsync(prompt, VoicePreview.SampleFor(language), prefix, language, VoiceCatalog.QwenAudio, CancellationToken.None);
            int n = S.Config.CustomVoices.Count(v => !v.IsClone) + 1;
            S.Config.CustomVoices.Insert(0, new CustomVoiceConfig
            {
                Id = r.VoiceId, Model = VoiceCatalog.QwenAudio, Name = T("自定义 {0}", n),
                Description = prompt.Length > 18 ? prompt[..18] + "…" : prompt, Language = language, Kind = "design", CreatedAt = DateTime.Now,
            });
            UseCustomVoice(r.VoiceId);
            S.Shell.Toast(T("已生成“{0}”并设为当前声音，正在试听", T("自定义 {0}", n)));
            await PlayAsync(SendTts(r.VoiceId), VoicePreview.SampleFor(language));
        }
        catch (Exception ex) { S.Shell.Toast(T("生成失败：") + ex.Message); }
        finally { Designing = false; }
    }

    /// <summary>音色列表加了一个自定义音色：重新载入，并设为发给队友当前语言时的声音。</summary>
    internal void UseCustomVoice(string voiceId)
    {
        VoiceCatalog.LoadCustom(S.Config);
        S.Config.Send.SetVoice(SendLanguage, voiceId);
        S.SaveConfig();
        Load();
        _applied();
    }

    /// <summary>自定义音色删了：重新载入；当前英文声音是它的话换成 fallback，别的语言里选了它的改回默认。</summary>
    internal void RemovedCustomVoice(string voiceId, string fallback)
    {
        VoiceCatalog.LoadCustom(S.Config);
        if (VoiceCatalog.PlatformId(S.Config.Send.Voice) == voiceId) // 包括它的“地道”选项
            S.Config.Send.Voice = string.IsNullOrWhiteSpace(fallback) ? new SendConfig().Voice : fallback;
        foreach (var language in S.Config.Send.LanguageVoices.Where(p => VoiceCatalog.PlatformId(p.Value) == voiceId).Select(p => p.Key).ToList())
            S.Config.Send.LanguageVoices.Remove(language);
        S.SaveConfig();
        Load();
        _applied();
    }
}
