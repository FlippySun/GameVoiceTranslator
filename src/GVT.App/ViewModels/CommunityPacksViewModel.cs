using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Config;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>社区术语包列表里的一项。</summary>
public sealed class CommunityPackItem : Observable
{
    private PackInstallState _state;
    private bool _busy;

    public CommunityPackItem(PackIndexEntry entry, PackInstallState state)
    {
        Entry = entry;
        _state = state;
    }

    public PackIndexEntry Entry { get; }
    public string Name => Entry.Name;
    public string Description => Entry.Description;
    public string Meta => string.Join(" · ", new[]
    {
        Entry.Game,
        T("{0} 个词", Entry.Entries),
        Entry.Callouts > 0 ? T("{0} 条报点", Entry.Callouts) : "",
        string.IsNullOrWhiteSpace(Entry.Author) ? "" : T("作者 {0}", Entry.Author),
        T("版本 {0}", Entry.Version),
    }.Where(s => s.Length > 0));

    public PackInstallState State { get => _state; set { if (Set(ref _state, value)) { Raise(nameof(ActionText)); Raise(nameof(CanInstall)); } } }
    public bool Busy { get => _busy; set { if (Set(ref _busy, value)) { Raise(nameof(ActionText)); Raise(nameof(CanInstall)); } } }
    public string ActionText => Busy ? T("下载中…") : State switch
    {
        PackInstallState.Installed => T("已安装"),
        PackInstallState.UpdateAvailable => T("更新"),
        _ => T("下载"),
    };
    public bool CanInstall => !Busy && State != PackInstallState.Installed;

    public void RefreshLanguage() { Raise(nameof(Meta)); Raise(nameof(ActionText)); }
}

/// <summary>“浏览社区术语包”对话框：读 GitHub 上的索引，下载 / 更新别人分享的术语包。</summary>
public sealed partial class CommunityPacksViewModel(AppServices services, TermsViewModel terms) : PageViewModel(services)
{
    private readonly PackCatalog _catalog = new();
    private List<CommunityPackItem> _all = new();

    public ObservableCollection<CommunityPackItem> Items { get; } = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _loadingIndex;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _filter = "";

    public bool Empty => !LoadingIndex && Error.Length == 0 && Items.Count == 0;

    partial void OnFilterChanged(string value) => ApplyFilter();
    partial void OnLoadingIndexChanged(bool value) => OnPropertyChanged(nameof(Empty));
    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(Empty));

    public async Task OpenAsync()
    {
        IsOpen = true;
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        LoadingIndex = true;
        Error = "";
        try
        {
            var index = await _catalog.FetchIndexAsync();
            _all = index.Packs.Select(p => new CommunityPackItem(p, PackCatalog.StateOf(p, S.Terms.Packs))).ToList();
        }
        catch (Exception ex)
        {
            _all = new();
            Error = ex.Message;
        }
        finally { LoadingIndex = false; }
        ApplyFilter();
    }

    /// <summary>截图演示用：不联网，直接显示给定的几项。</summary>
    internal void ShowDemo(IEnumerable<PackIndexEntry> entries)
    {
        IsOpen = true;
        LoadingIndex = false;
        Error = "";
        _all = entries.Select(p => new CommunityPackItem(p, PackCatalog.StateOf(p, S.Terms.Packs))).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = Filter.Trim();
        Items.Clear();
        foreach (var i in _all.Where(i => q.Length == 0 || new[] { i.Name, i.Entry.Game, i.Description, i.Entry.Author, i.Entry.Id }
                     .Any(s => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true))
                 .OrderBy(i => i.State == PackInstallState.UpdateAvailable ? 0 : 1).ThenBy(i => i.Entry.Game).ThenBy(i => i.Name))
            Items.Add(i);
        OnPropertyChanged(nameof(Empty));
    }

    [RelayCommand]
    private async Task Install(CommunityPackItem? item)
    {
        if (item == null || !item.CanInstall) return;
        item.Busy = true;
        try
        {
            var path = await _catalog.DownloadAsync(item.Entry);
            var pack = S.Terms.Import(path);
            item.State = PackInstallState.Installed;
            terms.Installed(pack);
            S.Shell.Toast(T("已安装“{0}”（{1} 个词），已切换到它", pack.Name, pack.Entries.Count));
        }
        catch (Exception ex) { S.Shell.Toast(T("下载失败：") + ex.Message); }
        finally { item.Busy = false; }
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void Contribute() => OpenUrl(PackCatalog.ContributeUrl);

    internal static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public override void RefreshLanguage()
    {
        foreach (var i in _all) i.RefreshLanguage();
    }
}
