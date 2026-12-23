using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Maintenance;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>更新后第一次打开时的“新功能”窗口；设置页里可以再看一遍。</summary>
public sealed partial class WhatsNewViewModel : PageViewModel
{
    private readonly Version _current;
    /// <summary>正在展示的这几个版本是哪种取法（换语言时照原样重取）。</summary>
    private Func<IReadOnlyList<VersionHighlights>> _source = () => Array.Empty<VersionHighlights>();

    public WhatsNewViewModel(AppServices services, Version? current = null) : base(services)
        => _current = current ?? UpdateChecker.CurrentVersion;

    [ObservableProperty] private bool _isOpen;

    public IReadOnlyList<Highlight> Items { get; private set; } = Array.Empty<Highlight>();
    public string VersionText { get; private set; } = "";

    /// <summary>启动时：上次看过的版本之后有新功能就弹出来。</summary>
    public void ShowIfUpdated()
    {
        var seen = S.Config.Update.SeenVersion;
        Show(() => WhatsNew.Since(seen, _current));
        if (!IsOpen) MarkSeen(); // 没有要展示的（小修小补的版本）：直接记下
    }

    /// <summary>设置页“查看新功能”。</summary>
    public void ShowLatest() => Show(() => WhatsNew.Latest(_current) is { } v ? new[] { v } : Array.Empty<VersionHighlights>());

    private void Show(Func<IReadOnlyList<VersionHighlights>> source)
    {
        _source = source;
        Fill();
        IsOpen = Items.Count > 0;
    }

    private void Fill()
    {
        var versions = _source();
        Items = versions.SelectMany(v => v.Items).ToList();
        VersionText = versions.Count > 0 ? T("版本 {0}", versions[0].Version.ToString(3)) : "";
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(VersionText));
    }

    public override void RefreshLanguage() => Fill();

    private void MarkSeen()
    {
        var now = _current.ToString(3);
        if (S.Config.Update.SeenVersion == now) return;
        S.Config.Update.SeenVersion = now;
        S.SaveConfig();
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        MarkSeen();
    }

    [RelayCommand]
    private void OpenChangelog()
    {
        try { Process.Start(new ProcessStartInfo(UpdateChecker.ReleasesPage) { UseShellExecute = true }); }
        catch (Exception ex) { S.Shell.Toast(ex.Message); }
    }
}
