using System.Windows;
using GVT.Core.Localization;

namespace GVT.App;

/// <summary>
/// 界面语言切换：左下角的“中 / EN”和设置页“常规”里各有一个入口（都在 SettingsViewModel），切换立即生效、记住选择。
/// XAML 里的文字通过 {l:T} 绑定自动刷新；代码里生成的文字在这里重新生成一次。
/// </summary>
public partial class MainWindow
{
    private void InitLanguage() => Loc.Instance.Changed += () => Dispatcher.BeginInvoke(RefreshLanguage);

    /// <summary>重新生成代码里设置的文字（状态、提示、列表等）。</summary>
    private void RefreshLanguage()
    {
        _setupVm.RefreshLanguage();
        _voiceVm.RefreshLanguage();
        _sessionVm.RefreshLanguage();
        _whatsNewVm.RefreshLanguage();
        _overlayVm.RefreshLanguage();
        UpdateBudgetTexts();
        _termsVm.RefreshLanguage();
        _diagVm.RefreshFeedbackCount();
        _settingsVm.RefreshLanguage();
        RefreshSoundboardLanguage();
        _review.RefreshLanguage();
        _homeVm.RefreshLanguage();
        RefreshStatus();
    }
}
