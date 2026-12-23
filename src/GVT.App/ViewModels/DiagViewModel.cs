using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>诊断与日志页：导出反馈包、运行日志。</summary>
public sealed partial class DiagViewModel : PageViewModel
{
    private const int MaxLines = 500;
    private readonly FeedbackStore _feedback;

    public DiagViewModel(AppServices services, FeedbackStore feedback) : base(services) => _feedback = feedback;

    public ObservableCollection<string> Lines { get; } = new();
    public bool HasLines => Lines.Count > 0;

    [ObservableProperty] private string _feedbackCountText = "";
    [ObservableProperty] private bool _exportAudio;

    public void Append(string line)
    {
        Lines.Add(line);
        if (Lines.Count > MaxLines) Lines.RemoveAt(0);
        if (Lines.Count == 1) OnPropertyChanged(nameof(HasLines));
    }

    public void RefreshFeedbackCount()
    {
        int n = _feedback.LoadAll().Count;
        FeedbackCountText = n == 0 ? T("还没有反馈过") : T("共 {0} 条反馈", n);
    }

    [RelayCommand]
    private void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("压缩包 (*.zip)|*.zip"),
            FileName = $"GVT-feedback-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Title = T("导出反馈包（日志里有你和队友说过的话，分享前请确认）"),
        };
        if (dlg.ShowDialog(S.Shell.Owner) != true) return;
        try
        {
            int n = _feedback.ExportPackage(dlg.FileName, ExportAudio, AppConfig.ConfigDirectory, UpdateChecker.CurrentVersion.ToString(3));
            S.Shell.Toast(T("已导出 {0}（{1} 个文件，不含 API Key）", Path.GetFileName(dlg.FileName), n));
        }
        catch (Exception ex) { S.Shell.Toast(T("导出失败：") + ex.Message); }
    }

    [RelayCommand]
    private void OpenLogs()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", Log.LogDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { S.Shell.Toast(ex.Message); }
    }
}
