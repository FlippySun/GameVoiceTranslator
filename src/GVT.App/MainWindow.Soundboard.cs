using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using GVT.App.Models;
using GVT.Core.Config;
using GVT.Core.Soundboard;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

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

    public void RefreshLanguage() { Raise(nameof(DurationText)); Raise(nameof(Tip)); Raise(nameof(DeleteTip)); }
}

/// <summary>语音包页面：点一下就把一段音频放给队友听。</summary>
public partial class MainWindow
{
    private SoundboardStore _soundboard = null!;
    private readonly ObservableCollection<SoundItem> _sounds = new();

    private void InitSoundboard()
    {
        _soundboard = new SoundboardStore(AppConfig.ConfigDirectory, System.IO.Path.Combine(AppContext.BaseDirectory, "soundboard"));
        SoundList.ItemsSource = _sounds;
        ReloadSounds();
        SbVolume.Value = _cfg.Soundboard.Volume;
        SbVolumeText.Text = $"{_cfg.Soundboard.Volume:P0}";
        SbMonitor.IsChecked = _cfg.Soundboard.MonitorInHeadphones;
        SoundboardPlayer.PlayingChanged += id =>
        {
            foreach (var s in _sounds) s.IsPlaying = s.Clip.Id == id;
        };
    }

    private void ReloadSounds()
    {
        _sounds.Clear();
        foreach (var c in _soundboard.Clips) _sounds.Add(new SoundItem(c) { IsPlaying = c.Id == SoundboardPlayer.PlayingId });
        SoundEmpty.Visibility = _sounds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSoundboardRestore();
    }

    private void UpdateSoundboardRestore()
    {
        int hidden = _soundboard.HiddenOfficialCount;
        SbRestore.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        SbRestoreText.Text = T("恢复默认（{0} 段）", hidden);
    }

    private void SoundboardRestore_Click(object sender, RoutedEventArgs e)
    {
        _soundboard.RestoreOfficial();
        ReloadSounds();
        Toast(T("自带语音已全部恢复"));
    }

    private void RefreshSoundboardLanguage()
    {
        foreach (var s in _sounds) s.RefreshLanguage();
        SbVolumeText.Text = $"{_cfg.Soundboard.Volume:P0}";
        UpdateSoundboardRestore();
    }

    private async void SoundPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not SoundItem item) return;
        try { await SoundboardPlayer.ToggleAsync(_cfg, _soundboard, item.Clip); }
        catch (Exception ex) { Toast(T("播放失败：") + ex.Message); }
    }

    private void SoundDelete_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not SoundItem item) return;
        if (SoundboardPlayer.PlayingId == item.Clip.Id) SoundboardPlayer.Stop();
        _soundboard.Remove(item.Clip.Id);
        SoundboardPlayer.Forget(item.Clip.Id);
        ReloadSounds();
        Toast(item.Clip.BuiltIn ? T("已隐藏“{0}”，可以点“恢复默认”找回来", item.Name) : T("已删掉“{0}”", item.Name));
    }

    private void SoundboardAdd_Click(object sender, RoutedEventArgs e)
    {
        var patterns = string.Join(";", SoundboardStore.Extensions.Select(x => "*" + x));
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("添加音频"),
            Filter = T("音频文件") + $" ({patterns})|{patterns}",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) == true) AddSounds(dlg.FileNames);
    }

    private void Soundboard_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Soundboard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddSounds(files);
    }

    private void AddSounds(IEnumerable<string> files)
    {
        int ok = 0;
        var failed = new List<string>();
        foreach (var f in files)
        {
            try { _soundboard.Add(f); ok++; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            { failed.Add(Path.GetFileName(f) + (GVT.Core.Localization.Loc.Instance.IsChinese ? "：" : ": ") + ex.Message); }
        }
        ReloadSounds();
        var sep = GVT.Core.Localization.Loc.Instance.IsChinese ? "；" : "; ";
        if (failed.Count == 0) Toast(T("已添加 {0} 段语音", ok));
        else Toast((ok > 0 ? T("已添加 {0} 段语音", ok) + sep : "") + T("没加进来：") + string.Join(sep, failed));
    }

    private void SoundboardSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || SbVolumeText == null) return;
        _cfg.Soundboard.Volume = (float)Math.Round(SbVolume.Value, 2);
        _cfg.Soundboard.MonitorInHeadphones = SbMonitor.IsChecked == true;
        SbVolumeText.Text = $"{_cfg.Soundboard.Volume:P0}";
        _cfg.Save();
    }
}
