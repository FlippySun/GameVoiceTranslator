using System.Windows;
using System.Windows.Threading;
using GVT.App.ViewModels;
using GVT.Core.Config;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>术语页（界面和逻辑在 Views/TermsPage、ViewModels/TermsViewModel）。</summary>
public partial class MainWindow
{
    private TermsViewModel _termsVm = null!;

    private void InitTerms()
    {
        _termsVm = new TermsViewModel(_services, () => _feedback.LoadAll());
        _termsVm.ActivePackChanged += UpdatePackLabel;
        // 翻译进行中改了术语：识别热词也跟着更新，不用停下来重新开始
        _terms.Changed += () => _engine?.RefreshTerms();
        _termsVm.ActivePackChanged += () => _engine?.RefreshTerms();
        PageTerms.DataContext = _termsVm;
        if (Environment.GetCommandLineArgs().Contains("--shot")) return; // 调试截图不受正在运行的游戏影响
        _gameTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => CheckGame(), Dispatcher);
        _gameTimer.Start();
    }

    private DispatcherTimer? _gameTimer;
    private readonly PackAutoSwitch _autoSwitch = new();

    /// <summary>每 2 秒看一次前台是不是某个术语包认识的游戏，是就换成那个包（翻译进行中也直接换，从下一句开始用）。</summary>
    private void CheckGame()
    {
        if (!_cfg.Terms.AutoSwitchPack) { _autoSwitch.Reset(); return; }
        var process = RawInputHotkeys.ForegroundProcessName();
        if (_autoSwitch.Observe(process, _terms) is not { } pack) return;
        Log.Info($"正在玩 {process}，术语包自动换成 {pack.Id}");
        _termsVm.SwitchForGame(pack);
    }

    /// <summary>切到术语页时。</summary>
    private void RefreshTermsPage() => _termsVm.OnShown();

    /// <summary>控制台上显示当前术语包。</summary>
    private void UpdatePackLabel() => HeroPackText.Text = T("术语：{0}", T(_terms.Current.PackName));

    private void HeroPack_Click(object sender, RoutedEventArgs e) => NavTerms.IsChecked = true;
}
