using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Maintenance;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>建议列表里的一条（可以取消勾选）。</summary>
public sealed class SuggestionItem(TermSuggestion s) : Observable
{
    private bool _selected = s.FromConversation;

    public TermSuggestion Suggestion { get; } = s;
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public string Text => TermSuggestions.Describe(Suggestion);
    public string Meta => $"{Suggestion.Pack} · " + (Suggestion.Kind switch { "remove" => T("屏蔽"), "change" => T("修改"), _ => T("新增") })
                          + (Suggestion.FromConversation ? " · " + T("对话记录里改正") : "");
}

/// <summary>
/// “帮助改进内置术语包”：列出“我的术语”里和内置包不同的词（默认勾选在对话记录里改正的），
/// 用户确认同意后，保存成文件 / 打开一个填好的 GitHub Issue。只含词条，不含录音、对话原文和 Key；软件不在后台上传。
/// </summary>
public sealed partial class SuggestionsViewModel(AppServices services, Func<IEnumerable<FeedbackRecord>> feedback) : PageViewModel(services)
{
    public ObservableCollection<SuggestionItem> Items { get; } = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand), nameof(SaveFileCommand))]
    private bool _consent;

    public bool Empty => Items.Count == 0;
    public int SelectedCount => Items.Count(i => i.Selected);

    public void Open()
    {
        Items.Clear();
        IEnumerable<FeedbackRecord> fb;
        try { fb = feedback(); } catch { fb = Array.Empty<FeedbackRecord>(); }
        foreach (var s in TermSuggestions.Collect(S.Terms, fb))
        {
            var item = new SuggestionItem(s);
            item.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(SelectedCount)); SubmitCommand.NotifyCanExecuteChanged(); SaveFileCommand.NotifyCanExecuteChanged(); };
            Items.Add(item);
        }
        Consent = false;
        OnPropertyChanged(nameof(Empty));
        OnPropertyChanged(nameof(SelectedCount));
        IsOpen = true;
    }

    private bool CanShare() => Consent && SelectedCount > 0;

    private List<TermSuggestion> Chosen() => Items.Where(i => i.Selected).Select(i => i.Suggestion).ToList();

    private static string Version => UpdateChecker.CurrentVersion.ToString(3);

    /// <summary>存成文件（Issue 太长时也用它，让用户拖进 Issue）。返回保存的路径；取消返回 null。</summary>
    private string? SaveTo()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("术语建议 (*.json)|*.json"),
            FileName = $"term-suggestions-{DateTime.Now:yyyyMMdd-HHmm}.json",
            Title = T("保存术语建议"),
        };
        if (dlg.ShowDialog(S.Shell.Owner) != true) return null;
        File.WriteAllText(dlg.FileName, TermSuggestions.ToJson(Chosen(), Version));
        return dlg.FileName;
    }

    [RelayCommand(CanExecute = nameof(CanShare))]
    private void SaveFile()
    {
        try
        {
            if (SaveTo() is { } path) S.Shell.Toast(T("已保存：") + Path.GetFileName(path));
        }
        catch (Exception ex) { S.Shell.Toast(T("保存失败：") + ex.Message); }
    }

    [RelayCommand(CanExecute = nameof(CanShare))]
    private void Submit()
    {
        var chosen = Chosen();
        var url = TermSuggestions.IssueUrl(chosen, Version, out bool attach);
        if (attach)
        {
            // 条目太多，地址放不下：先存成文件，再打开 Issue 页面让用户把文件拖进去
            string? path;
            try { path = SaveTo(); }
            catch (Exception ex) { S.Shell.Toast(T("保存失败：") + ex.Message); return; }
            if (path == null) return;
            CommunityPacksViewModel.OpenUrl(url);
            S.Shell.Toast(T("条目较多，请把刚保存的 {0} 拖进打开的 GitHub 页面再提交", Path.GetFileName(path)));
        }
        else
        {
            CommunityPacksViewModel.OpenUrl(url);
            S.Shell.Toast(T("已在浏览器里打开填好的 GitHub Issue，确认内容后点提交即可"));
        }
        IsOpen = false;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;
}
