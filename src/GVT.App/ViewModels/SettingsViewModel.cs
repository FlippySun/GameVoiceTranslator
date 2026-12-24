using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Localization;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>设置页：语言、关闭方式、管理员身份、日志占用、保存识别音频、更新。</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    /// <summary>正在写的这一局延迟表（清理日志时不能删）。</summary>
    private readonly Func<string?> _sessionCsv;

    public SettingsViewModel(AppServices services, Func<string?> sessionCsv) : base(services)
    {
        _sessionCsv = sessionCsv;
        Sync();
    }

    /// <summary>打开了“自动检查更新”。</summary>
    public event Action? AutoCheckEnabled;
    public event Action? CheckUpdateRequested;
    public event Action? WhatsNewRequested;
    /// <summary>打开了“以管理员身份运行”，但现在不是管理员。</summary>
    public event Action? RunAsAdminRequested;

    [ObservableProperty] private CloseAction _closeAction;
    [ObservableProperty] private bool _runAsAdmin;
    [ObservableProperty] private int _logsMaxMb;
    [ObservableProperty] private string _logsSizeText = "";
    [ObservableProperty] private bool _saveAudio;
    [ObservableProperty] private bool _autoCheck;
    [ObservableProperty] private string _updateCheckText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckUpdate))]
    private bool _checkingUpdate;

    public bool CanCheckUpdate => !CheckingUpdate;
    /// <summary>界面语言下拉框（左下角和设置页各一个）。</summary>
    public IReadOnlyList<LanguageChoice> UiLanguages { get; } = Loc.Languages.Select(l => new LanguageChoice(l.Code, l.Name)).ToList();
    public string UiLanguage
    {
        get => Loc.Instance.Language;
        set { if (value != null && value != Loc.Instance.Language) SetLanguage(value); }
    }
    public string VersionText => T("当前版本 {0}", UpdateChecker.CurrentVersion.ToString(3));

    /// <summary>从配置重新读一遍（别处改了配置时）。</summary>
    public void Sync()
    {
        Loading = true;
        try
        {
            var c = S.Config;
            CloseAction = c.General.CloseAction;
            RunAsAdmin = c.General.RunAsAdmin;
            LogsMaxMb = c.Debug.LogsMaxMb switch { 200 => 200, 1000 => 1000, 2000 => 2000, <= 0 => 0, _ => 500 };
            SaveAudio = c.Debug.SaveUtteranceAudio;
            AutoCheck = c.Update.AutoCheck;
        }
        finally { Loading = false; }
    }

    [RelayCommand]
    private void SetLanguage(string code)
    {
        if (code == Loc.Instance.Language) { OnPropertyChanged(nameof(UiLanguage)); return; }
        S.Config.General.Language = code;
        S.Config.Save();
        Loc.Instance.SetLanguage(code);
        OnPropertyChanged(nameof(UiLanguage));
    }

    partial void OnCloseActionChanged(CloseAction value)
    {
        if (Loading) return;
        S.Config.General.CloseAction = value;
        S.Config.Save();
    }

    partial void OnRunAsAdminChanged(bool value)
    {
        if (Loading) return;
        S.Config.General.RunAsAdmin = value;
        S.Config.Save();
        if (value && !Elevation.IsElevated) RunAsAdminRequested?.Invoke();
    }

    partial void OnLogsMaxMbChanged(int value)
    {
        if (Loading) return;
        S.Config.Debug.LogsMaxMb = value;
        S.Config.Save();
        _ = CleanLogsAsync(silent: true);
    }

    partial void OnSaveAudioChanged(bool value)
    {
        if (Loading) return;
        S.Config.Debug.SaveUtteranceAudio = value;
        S.Config.Save();
        S.Shell.Toast(value ? T("下次开始翻译时会保存识别音频") : T("已关闭保存识别音频"));
    }

    partial void OnAutoCheckChanged(bool value)
    {
        if (Loading) return;
        S.Config.Update.AutoCheck = value;
        S.Config.Save();
        if (value) AutoCheckEnabled?.Invoke();
    }

    [RelayCommand]
    private void CheckUpdate() => CheckUpdateRequested?.Invoke();

    [RelayCommand]
    private void ShowWhatsNew() => WhatsNewRequested?.Invoke();

    [RelayCommand]
    private Task CleanLogsNow() => CleanLogsAsync(silent: false);

    /// <summary>按设置的上限清理日志目录，并刷新占用显示。</summary>
    public async Task CleanLogsAsync(bool silent)
    {
        var dir = Log.LogDirectory;
        long max = S.Config.Debug.LogsMaxMb > 0 ? S.Config.Debug.LogsMaxMb * 1024L * 1024 : 0;
        var protect = new[] { Log.CurrentFile, _sessionCsv() };
        try
        {
            var r = await Task.Run(() => LogJanitor.Clean(dir, max, protect));
            LogsSizeText = T("现在占用 {0} MB", LogJanitor.Mb(r.BytesAfter)) + (r.FilesDeleted > 0 ? T("，刚清理了 {0} 个旧文件", r.FilesDeleted) : "");
            if (!silent)
                S.Shell.Toast(max <= 0 ? T("当前设置为不限大小，没有清理")
                    : r.FilesDeleted > 0 ? T("已删除 {0} 个旧文件，释放 {1} MB", r.FilesDeleted, LogJanitor.Mb(r.BytesBefore - r.BytesAfter))
                    : T("没有超过上限，不需要清理"));
        }
        catch (Exception ex)
        {
            Log.Warn("日志清理失败：" + ex.Message);
            if (!silent) S.Shell.Toast(T("清理失败：") + ex.Message);
        }
    }

    public override void RefreshLanguage()
    {
        OnPropertyChanged(nameof(UiLanguage));
        OnPropertyChanged(nameof(VersionText));
        _ = CleanLogsAsync(silent: true);
    }
}
