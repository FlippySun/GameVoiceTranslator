using System.Windows;
using GVT.Core.Config;
using GVT.Core.Localization;

namespace GVT.App;

/// <summary>
/// 语种：翻译用的四个语种（控制台和托盘里换），以及界面语言。
/// 界面语言切换：左下角的“中 / EN”和设置页“常规”里各有一个入口（都在 SettingsViewModel），切换立即生效、记住选择。
/// XAML 里的文字通过 {l:T} 绑定自动刷新；代码里生成的文字在这里重新生成一次。
/// </summary>
public partial class MainWindow
{
    private void InitLanguage() => Loc.Instance.Changed += () => Dispatcher.BeginInvoke(RefreshLanguage);

    /// <summary>控制台或托盘里换了语种：记下来，正在翻译的话下一句按新语种来，跟语种有关的页面重新生成。</summary>
    private void SetLanguageChoice(LanguageRole role, string code)
    {
        if (_cfg.Languages.Get(role) == code) return;
        _cfg.Languages.Set(role, code);
        _cfg.Save();
        SyncTimelineLanguages();
        _host.Engine?.ApplyLanguages();
        _voiceVm.Load();
        _termsVm.RefreshLanguage();
        _overlayVm.LoadHotkeys(); // “按住说话”的说明跟着发给队友的语种变
        _homeVm.Refresh();
    }

    /// <summary>对话卡片上的方向标记（“中 → EN”）先按设置标，识别出实际语种后由引擎改正。</summary>
    private void SyncTimelineLanguages()
    {
        var l = _cfg.Languages;
        _timeline.SendLanguages = $"{l.Speak}>{l.Send}";
        _timeline.ReceiveLanguages = $"{l.Mate}>{l.Hear}";
    }

    /// <summary>重新生成代码里设置的文字（状态、提示、列表等）。</summary>
    private void RefreshLanguage()
    {
        _shell.Language = Loc.Instance.Language;
        foreach (var t in _shell.Feedback.Types) t.RefreshLanguage();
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
        _tray?.RefreshLanguage(_host.Running);
        RefreshStatus();
        _data.Refresh();
    }
}
