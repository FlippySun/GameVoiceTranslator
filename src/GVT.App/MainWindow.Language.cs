using System.Windows;
using System.Windows.Controls;
using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>
/// 界面语言切换：左下角的“中 / EN”和设置页“常规”里各有一个入口，切换立即生效、记住选择。
/// XAML 里的文字通过 {l:T} 绑定自动刷新；代码里生成的文字在这里重新生成一次。
/// </summary>
public partial class MainWindow
{
    private string _guideKey = "MW4";

    private void InitLanguage()
    {
        SyncLanguageButtons();
        Loc.Instance.Changed += () => Dispatcher.BeginInvoke(RefreshLanguage);
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string code || code == Loc.Instance.Language) { SyncLanguageButtons(); return; }
        _cfg.General.Language = code;
        _cfg.Save();
        Loc.Instance.SetLanguage(code);
    }

    private void SyncLanguageButtons()
    {
        bool zh = Loc.Instance.IsChinese;
        SideLangZh.IsChecked = SetLangZh.IsChecked = zh;
        SideLangEn.IsChecked = SetLangEn.IsChecked = !zh;
    }

    /// <summary>重新生成代码里设置的文字（状态、提示、列表等）。</summary>
    private void RefreshLanguage()
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            SyncLanguageButtons();
            LoadDevices();
            ShowGuide(_guideKey);
            StreamOption_Changed(this, new RoutedEventArgs());
            LoadVoices();
            LoadSpeakerSettings();
            LoadHotkeys();
            UpdateKeyStatus();
            UpdateOverlayTexts();
            UpdateBudgetTexts();
            UpdatePackLabel();
            var pack = PackCombo.SelectedItem;
            PackCombo.ItemsSource = null;
            PackCombo.ItemsSource = _terms.Packs.OrderBy(p => p.BuiltIn ? 0 : 1).ThenBy(p => p.Id == GVT.Core.Config.TermStore.DefaultPackId ? 0 : 1).ThenBy(p => p.Name).ToList();
            PackCombo.SelectedItem = pack;
            var cat = TermCategory.SelectedIndex;
            var cats = TermCategory.ItemsSource;
            TermCategory.ItemsSource = null;
            TermCategory.ItemsSource = cats;
            TermCategory.SelectedIndex = Math.Max(0, cat);
            var edCats = EdCategory.ItemsSource;
            var edSel = EdCategory.SelectedItem;
            EdCategory.ItemsSource = null;
            EdCategory.ItemsSource = edCats;
            EdCategory.SelectedItem = edSel;
            RefreshTermList();
            UpdateFeedbackCount();
            VersionText.Text = T("当前版本 {0}", GVT.Core.Maintenance.UpdateChecker.CurrentVersion.ToString(3));
            _ = CleanLogsAsync(silent: true);
            foreach (var item in _timeline.Items) item.RefreshLanguage();
            RefreshSoundboardLanguage();
            UpdateHero();
            RefreshStatus();
        }
        finally { _loading = wasLoading; }
    }
}
