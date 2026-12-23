using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>赛后复盘：逻辑在 <see cref="ReviewViewModel"/>，这里只管滚动和回车。</summary>
public partial class ReviewDialog : UserControl
{
    public ReviewDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ReviewViewModel old) old.Focus -= BringIntoView;
            if (e.NewValue is ReviewViewModel vm) vm.Focus += BringIntoView;
        };
        SizeChanged += (_, e) => Scroll.MaxHeight = Math.Max(160, e.NewSize.Height - 240);
    }

    private void BringIntoView(ReviewItem item)
        => Dispatcher.BeginInvoke(() => (ItemList.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement)?.BringIntoView(), DispatcherPriority.Background);

    /// <summary>改正内容后按回车 = 保存，Esc = 不改了。</summary>
    private void Edit_KeyDown(object sender, KeyEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ReviewItem item || DataContext is not ReviewViewModel vm) return;
        if (e.Key == Key.Enter) { vm.SaveWrongCommand.Execute(item); e.Handled = true; }
        else if (e.Key == Key.Escape) { item.Editing = false; e.Handled = true; }
    }
}
