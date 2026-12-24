using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Localization;
using GVT.Core.Soundboard;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>语音包列表里的一项。</summary>
public sealed class SoundItem : Observable
{
    private bool _isPlaying;

    public SoundItem(SoundClip clip) => Clip = clip;

    public SoundClip Clip { get; }
    public string Name => Clip.Name;
    public string DurationText => T("{0} 秒", Clip.Seconds.ToString("0.0"));
    public string Tip => T("点一下放给队友听，再点一下停止");
    public string DeleteTip => Clip.BuiltIn ? T("隐藏这段自带语音（可以“恢复默认”）") : T("从语音包里删掉（原文件不受影响）");
    public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }

    private int _wheelSlot;
    /// <summary>在轮盘第几格（从 1 数）；0 = 不在轮盘上。</summary>
    public int WheelSlot
    {
        get => _wheelSlot;
        set { if (Set(ref _wheelSlot, value)) { Raise(nameof(OnWheel)); Raise(nameof(WheelText)); Raise(nameof(WheelTip)); } }
    }
    public bool OnWheel => WheelSlot > 0;
    public string WheelText => OnWheel ? T("轮盘 {0}", WheelSlot) : T("＋轮盘");
    public string WheelTip => OnWheel ? T("轮盘第 {0} 格（顺时针，正上方为第 1 格），点击移除", WheelSlot) : T("放到语音轮盘上（最多 8 段）");

    public void RefreshLanguage()
    {
        Raise(nameof(DurationText)); Raise(nameof(Tip)); Raise(nameof(DeleteTip));
        Raise(nameof(WheelText)); Raise(nameof(WheelTip));
    }
}

/// <summary>语音包页面：点一下就把一段音频放给队友听。</summary>
public sealed partial class SoundboardViewModel : PageViewModel
{
    public SoundboardViewModel(AppServices services, SoundboardStore store) : base(services)
    {
        Store = store;
        Loading = true;
        Volume = S.Config.Soundboard.Volume;
        Monitor = S.Config.Soundboard.MonitorInHeadphones;
        Loading = false;
        Reload();
        SoundboardPlayer.PlayingChanged += id =>
        {
            foreach (var s in Sounds) s.IsPlaying = s.Clip.Id == id;
        };
    }

    public SoundboardStore Store { get; }
    public ObservableCollection<SoundItem> Sounds { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText))]
    private double _volume;

    [ObservableProperty]
    private bool _monitor;

    public string VolumeText => $"{Volume:P0}";
    public bool HasSounds => Sounds.Count > 0;
    public int HiddenCount => Store.HiddenOfficialCount;
    public bool CanRestore => HiddenCount > 0;
    public string RestoreText => T("恢复默认（{0} 段）", HiddenCount);

    // ---------- 语音轮盘 ----------

    private bool HasWheelKey => !string.IsNullOrEmpty(S.Config.Hotkeys.SoundWheel);
    public string WheelHint => HasWheelKey
        ? T("语音轮盘：游戏里按住 {0}，滑向想放的那段，松手就发。", KeyNames.Of(S.Config.Hotkeys.SoundWheel))
        : T("语音轮盘：设置按键后，在游戏里按住即可选语音。");
    public string WheelKeyText => HasWheelKey ? T("改按键") : T("设置按键");

    [RelayCommand]
    private void SetWheelKey() => S.Shell.Navigate("overlay");

    [RelayCommand]
    private void ToggleWheel(SoundItem? item)
    {
        if (item == null) return;
        var ids = WheelSelector.Pick(Store.Clips, S.Config.Soundboard.WheelIds).Select(c => c.Id).ToList();
        if (!ids.Remove(item.Clip.Id))
        {
            if (ids.Count >= WheelSelector.MaxSlots) { S.Shell.Toast(T("轮盘最多放 8 段，先拿下一段")); return; }
            ids.Add(item.Clip.Id);
        }
        S.Config.Soundboard.WheelIds = ids;
        S.SaveConfig();
        MarkWheelSlots();
    }

    private void MarkWheelSlots()
    {
        var slots = WheelSelector.Pick(Store.Clips, S.Config.Soundboard.WheelIds).Select((c, i) => (c.Id, Slot: i + 1)).ToDictionary(x => x.Id, x => x.Slot);
        foreach (var s in Sounds) s.WheelSlot = slots.GetValueOrDefault(s.Clip.Id);
    }

    /// <summary>轮盘按键改了。</summary>
    public void RefreshWheel()
    {
        OnPropertyChanged(nameof(WheelHint));
        OnPropertyChanged(nameof(WheelKeyText));
    }

    partial void OnVolumeChanged(double value)
    {
        if (Loading) return;
        S.Config.Soundboard.Volume = (float)Math.Round(value, 2);
        S.SaveConfig();
    }

    partial void OnMonitorChanged(bool value)
    {
        if (Loading) return;
        S.Config.Soundboard.MonitorInHeadphones = value;
        S.SaveConfig();
    }

    public void Reload()
    {
        Sounds.Clear();
        foreach (var c in Store.Clips) Sounds.Add(new SoundItem(c) { IsPlaying = c.Id == SoundboardPlayer.PlayingId });
        MarkWheelSlots();
        OnPropertyChanged(nameof(HasSounds));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(RestoreText));
    }

    [RelayCommand]
    private async Task Play(SoundItem? item)
    {
        if (item == null) return;
        try { await SoundboardPlayer.ToggleAsync(S.Config, Store, item.Clip); }
        catch (Exception ex) { S.Shell.Toast(T("播放失败：") + ex.Message); }
    }

    [RelayCommand]
    private void Delete(SoundItem? item)
    {
        if (item == null) return;
        if (SoundboardPlayer.PlayingId == item.Clip.Id) SoundboardPlayer.Stop();
        Store.Remove(item.Clip.Id);
        SoundboardPlayer.Forget(item.Clip.Id);
        Reload();
        S.Shell.Toast(item.Clip.BuiltIn ? T("已隐藏“{0}”，可以点“恢复默认”找回来", item.Name) : T("已删掉“{0}”", item.Name));
    }

    [RelayCommand]
    private void Restore()
    {
        Store.RestoreOfficial();
        Reload();
        S.Shell.Toast(T("自带语音已全部恢复"));
    }

    [RelayCommand]
    private void Add()
    {
        var patterns = string.Join(";", SoundboardStore.Extensions.Select(x => "*" + x));
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("添加音频"),
            Filter = T("音频文件") + $" ({patterns})|{patterns}",
            Multiselect = true,
        };
        if (dlg.ShowDialog(S.Shell.Owner) == true) AddFiles(dlg.FileNames);
    }

    /// <summary>添加音频文件（选文件或拖进来）。</summary>
    public void AddFiles(IEnumerable<string> files)
    {
        int ok = 0;
        var failed = new List<string>();
        foreach (var f in files)
        {
            try { Store.Add(f); ok++; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            { failed.Add(Path.GetFileName(f) + (Loc.Instance.UsesFullWidthPunctuation ? "：" : ": ") + ex.Message); }
        }
        Reload();
        var sep = Loc.Instance.UsesFullWidthPunctuation ? "；" : "; ";
        if (failed.Count == 0) S.Shell.Toast(T("已添加 {0} 段语音", ok));
        else S.Shell.Toast((ok > 0 ? T("已添加 {0} 段语音", ok) + sep : "") + T("没加进来：") + string.Join(sep, failed));
    }

    public override void RefreshLanguage()
    {
        foreach (var s in Sounds) s.RefreshLanguage();
        OnPropertyChanged(nameof(VolumeText));
        OnPropertyChanged(nameof(RestoreText));
        RefreshWheel();
    }
}
