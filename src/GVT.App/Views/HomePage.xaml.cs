using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GVT.App.Models;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>控制台页。音量条、对话滚动这些纯界面的事在这里，其余在 HomeViewModel。</summary>
public partial class HomePage : UserControl
{
    private bool _scrollPending;

    public HomePage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not HomeViewModel vm) return;
            vm.LevelsPushed += (mic, source) => { MicMeter.Push(mic); SrcMeter.Push(source); };
            vm.Items.CollectionChanged += (_, _) => ScrollToEndLater();
        };
    }

    /// <summary>对话列表自带的滚动条（在列表模板里）。</summary>
    public ScrollViewer? TimelineScroll
    {
        get
        {
            TimelineList.ApplyTemplate();
            return TimelineList.Template?.FindName("Scroll", TimelineList) as ScrollViewer;
        }
    }

    /// <summary>有新的话就滚到底；一次加很多句（打开历史记录）时只滚一次。</summary>
    private void ScrollToEndLater()
    {
        if (_scrollPending) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(() => { _scrollPending = false; TimelineScroll?.ScrollToEnd(); }, DispatcherPriority.Background);
    }

    private void WhoChip_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TimelineItem item || DataContext is not HomeViewModel vm) return;
        vm.PickSpeaker(item);
        e.Handled = true;
    }
}
