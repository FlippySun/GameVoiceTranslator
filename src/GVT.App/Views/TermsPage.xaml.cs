using System.Windows.Controls;
using System.Windows.Threading;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>术语页。编辑框打开时把光标放到要填的那一栏（界面细节，留在这里）。</summary>
public partial class TermsPage : UserControl
{
    public TermsPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is TermsViewModel vm)
                vm.FocusEditor += enFirst => Dispatcher.BeginInvoke(() => (enFirst ? EdEn : EdZh).Focus(), DispatcherPriority.Input);
        };
    }

    /// <summary>点同意说明的文字也能切换开关。</summary>
    private void ConsentText_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ConsentBox.IsChecked = ConsentBox.IsChecked != true;
}
