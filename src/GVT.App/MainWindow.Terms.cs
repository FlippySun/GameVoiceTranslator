using System.Windows;
using GVT.App.ViewModels;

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
        PageTerms.DataContext = _termsVm;
    }

    /// <summary>切到术语页时。</summary>
    private void RefreshTermsPage() => _termsVm.OnShown();

    /// <summary>控制台上显示当前术语包。</summary>
    private void UpdatePackLabel() => HeroPackText.Text = T("术语：{0}", T(_terms.Current.PackName));

    private void HeroPack_Click(object sender, RoutedEventArgs e) => NavTerms.IsChecked = true;
}
