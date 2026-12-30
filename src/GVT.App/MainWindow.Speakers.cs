using GVT.App.ViewModels;
using CommunityToolkit.Mvvm.Input;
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
    private bool IsCurrentSession(TimelineItem item) => _host.Running && item.Session == _host.Sessions.Current?.Session;

    private void InitSpeakers()
    {
        _shell.Speaker.RenameCommand = new RelayCommand(RenameFromPopup);
        _shell.Speaker.CloseCommand = new RelayCommand(() => _shell.Speaker.IsOpen = false);
    }

    private void OpenSpeakerPopup(TimelineItem item)
    {
        if (!item.IsMate) return;
        if (item.SpeakerKey == null && !IsCurrentSession(item)) return;
        _spItem = item;
        var v = _shell.Speaker;
        v.Title = item.Who;
        v.Name = item.SpeakerName ?? "";
        v.NameEnabled = item.SpeakerKey != null;

        var others = _timeline.SpeakersIn(item.Session).Where(k => k != item.SpeakerKey).ToList();
        var moves = new List<SpeakerButton>();
        var merges = new List<SpeakerButton>();
        SpeakerButton Button(string text, Action onClick) => new() { Text = text, Command = new RelayCommand(() => { onClick(); v.IsOpen = false; }) };
        bool editable = IsCurrentSession(item);
        foreach (var k in others)
        {
            moves.Add(Button(SpeakerLabel(item.Session, k), () => MoveSentence(item, k)));
            if (item.SpeakerKey != null) merges.Add(Button(SpeakerLabel(item.Session, k), () => MergeSpeaker(item, k)));
        }
        moves.Add(Button(T("新的队友"), () => MoveSentence(item, null)));
        v.Moves = moves;
        v.Merges = merges;
        v.Editable = editable;
        v.Note = editable ? T("改正之后，以后的判断会按改过的来。") : T("上一局的队友只能改名。");
        v.IsOpen = true;
    }

    private string SpeakerLabel(string session, string key) => _timeline.SpeakerName(session, key) is { } n ? $"{n}（{key}）" : T("队友 {0}", key);

    private void RenameFromPopup()
    {
        if (_spItem?.SpeakerKey is not { } key) return;
        var name = _shell.Speaker.Name;
        _timeline.RenameSpeaker(_spItem.Session, key, name);
        _shell.Speaker.IsOpen = false;
        Toast(string.IsNullOrWhiteSpace(name) ? T("已恢复成“{0}”", T("队友 {0}", key)) : T("{0} 改名为“{1}”", T("队友 {0}", key), name.Trim()));
    }

    /// <summary>这句其实是 key 说的（null = 新的队友）。</summary>
    private void MoveSentence(TimelineItem item, string? key)
    {
        var tracker = _host.Engine?.Speakers;
        string? label = tracker?.Clusterer.Reassign(item.Id, key);
        // 这句没有声纹（太短）：只改界面上的标注
        label ??= key ?? NextFreeLabel(item.Session);
        _timeline.SetSpeaker(item, label);
        Toast(T("这句改成了{0}", _timeline.SpeakerName(item.Session, label) ?? T("队友 {0}", label)));
    }

    private void MergeSpeaker(TimelineItem item, string into)
    {
        if (item.SpeakerKey is not { } from) return;
        _host.Engine?.Speakers?.Clusterer.Merge(from, into);
        _timeline.MergeSpeakers(item.Session, from, into);
        Toast(T("{0} 已合并到{1}", T("队友 {0}", from), _timeline.SpeakerName(item.Session, into) ?? T("队友 {0}", into)));
    }

    private string NextFreeLabel(string session)
    {
        var used = _timeline.SpeakersIn(session).Concat(_host.Engine?.Speakers?.Clusterer.Speakers ?? []).ToHashSet();
        for (int i = 0; ; i++) if (!used.Contains(SpeakerClusterer.LabelFor(i))) return SpeakerClusterer.LabelFor(i);
    }
}
