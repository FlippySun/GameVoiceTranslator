using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GVT.App.Models;
using GVT.Core.Speakers;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>区分队友：对话卡片上点“队友 A”改名、改正这句是谁说的、合并两个队友。</summary>
public partial class MainWindow
{
    private TimelineItem? _spItem;

    /// <summary>这张卡片是不是正在进行的这一局（只有这一局可以改归属、合并，引擎里还有声纹）。</summary>
    private bool IsCurrentSession(TimelineItem item) => _engine != null && _report != null && item.Session == _report.Session;

    private void WhoChip_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TimelineItem item || !item.IsMate) return;
        if (item.SpeakerKey == null && !IsCurrentSession(item)) return;
        _spItem = item;
        SpTitle.Text = item.Who;
        SpName.Text = item.SpeakerName ?? "";
        SpName.IsEnabled = item.SpeakerKey != null;

        var others = _timeline.SpeakersIn(item.Session).Where(k => k != item.SpeakerKey).ToList();
        SpMoveButtons.Children.Clear();
        SpMergeButtons.Children.Clear();
        bool editable = IsCurrentSession(item);
        foreach (var k in others)
        {
            SpMoveButtons.Children.Add(SpButton(SpeakerLabel(item.Session, k), () => MoveSentence(item, k)));
            if (item.SpeakerKey != null) SpMergeButtons.Children.Add(SpButton(SpeakerLabel(item.Session, k), () => MergeSpeaker(item, k)));
        }
        SpMoveButtons.Children.Add(SpButton(T("新的队友"), () => MoveSentence(item, null)));
        SpMergeLabel.Visibility = SpMergeButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SpEditPanel.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        SpNote.Text = editable
            ? T("改正之后，以后的判断会按改过的来。")
            : T("上一局的队友只能改名。");
        SpeakerPopup.IsOpen = true;
        if (SpName.IsEnabled) Dispatcher.BeginInvoke(() => { SpName.Focus(); SpName.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
        e.Handled = true;
    }

    private string SpeakerLabel(string session, string key) => _timeline.SpeakerName(session, key) is { } n ? $"{n}（{key}）" : T("队友 {0}", key);

    private Button SpButton(string text, Action onClick)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("BtnBase"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
        b.Click += (_, _) => { onClick(); SpeakerPopup.IsOpen = false; };
        return b;
    }

    private void SpRename_Click(object sender, RoutedEventArgs e)
    {
        if (_spItem?.SpeakerKey is not { } key) return;
        _timeline.RenameSpeaker(_spItem.Session, key, SpName.Text);
        SpeakerPopup.IsOpen = false;
        Toast(string.IsNullOrWhiteSpace(SpName.Text) ? T("已恢复成“{0}”", T("队友 {0}", key)) : T("{0} 改名为“{1}”", T("队友 {0}", key), SpName.Text.Trim()));
    }

    private void SpName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SpRename_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { SpeakerPopup.IsOpen = false; e.Handled = true; }
    }

    /// <summary>这句其实是 key 说的（null = 新的队友）。</summary>
    private void MoveSentence(TimelineItem item, string? key)
    {
        var tracker = _engine?.Speakers;
        string? label = tracker?.Clusterer.Reassign(item.Id, key);
        // 这句没有声纹（太短）：只改界面上的标注
        label ??= key ?? NextFreeLabel(item.Session);
        _timeline.SetSpeaker(item, label);
        Toast(T("这句改成了{0}", _timeline.SpeakerName(item.Session, label) ?? T("队友 {0}", label)));
    }

    private void MergeSpeaker(TimelineItem item, string into)
    {
        if (item.SpeakerKey is not { } from) return;
        _engine?.Speakers?.Clusterer.Merge(from, into);
        _timeline.MergeSpeakers(item.Session, from, into);
        Toast(T("{0} 已合并到{1}", T("队友 {0}", from), _timeline.SpeakerName(item.Session, into) ?? T("队友 {0}", into)));
    }

    private string NextFreeLabel(string session)
    {
        var used = _timeline.SpeakersIn(session).Concat(_engine?.Speakers?.Clusterer.Speakers ?? []).ToHashSet();
        for (int i = 0; ; i++) if (!used.Contains(SpeakerClusterer.LabelFor(i))) return SpeakerClusterer.LabelFor(i);
    }
}

/// <summary>音色下拉框的一项（显示名字）。</summary>
public sealed record VoiceChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

public partial class MainWindow
{
    private ComboBox[] SpeakerVoiceBoxes => new[] { SpVoice0, SpVoice1, SpVoice2, SpVoice3 };

    private void LoadSpeakerSettings()
    {
        SpeakerIdCheck.IsChecked = _cfg.Receive.SpeakerId;
        PerSpeakerCheck.IsChecked = _cfg.Receive.PerSpeakerVoices;
        var choices = GVT.Core.Config.VoiceCatalog.ChineseAll.Select(v => new VoiceChoice(v.Id, $"{v.DisplayName} · {v.DisplayDescription}")).ToList();
        var boxes = SpeakerVoiceBoxes;
        for (int i = 0; i < boxes.Length; i++)
        {
            boxes[i].ItemsSource = choices;
            var id = i < _cfg.Receive.SpeakerVoices.Count ? _cfg.Receive.SpeakerVoices[i] : null;
            boxes[i].SelectedItem = choices.FirstOrDefault(c => c.Id == id) ?? choices.ElementAtOrDefault(i);
        }
        PerSpeakerPanel.IsEnabled = _cfg.Receive.PerSpeakerVoices;
        PerSpeakerPanel.Opacity = _cfg.Receive.PerSpeakerVoices ? 1 : 0.5;
    }

    private void PerSpeaker_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Receive.PerSpeakerVoices = PerSpeakerCheck.IsChecked == true;
        PerSpeakerPanel.IsEnabled = _cfg.Receive.PerSpeakerVoices;
        PerSpeakerPanel.Opacity = _cfg.Receive.PerSpeakerVoices ? 1 : 0.5;
        SaveSpeakerVoices();
        if (_cfg.Receive.PerSpeakerVoices && !_cfg.Receive.SpeakerId) Toast(T("还需要在“设备与接入”里打开“区分不同队友”"));
    }

    private void SpeakerVoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        SaveSpeakerVoices();
        if (sender is ComboBox { SelectedItem: VoiceChoice v }) _ = PreviewVoiceByIdAsync(v.Id);
    }

    private void SaveSpeakerVoices()
    {
        _cfg.Receive.SpeakerVoices = SpeakerVoiceBoxes.Select(b => (b.SelectedItem as VoiceChoice)?.Id ?? "").ToList();
        _cfg.Save();
    }
}

public partial class MainWindow
{
    /// <summary>选了某个队友的音色后在耳机里试听一下。</summary>
    private async Task PreviewVoiceByIdAsync(string voiceId)
    {
        var key = GVT.Core.Config.SecretStore.GetApiKey();
        if (key == null) return;
        var tts = GVT.Core.Config.VoiceCatalog.Resolve(voiceId, _cfg.Receive.TtsRate, _cfg.Receive.Style, _cfg.Receive.CustomInstruction, _cfg.DashScope.TtsModel, "zh");
        try { await VoicePreview.PlayAsync(_cfg, key, tts, VoicePreview.ChineseSample); }
        catch (Exception ex) { Toast(T("试听失败：") + ex.Message); }
    }
}
