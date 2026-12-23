using System.Windows.Controls;
using System.Windows.Threading;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>诊断与日志页。看得见的时候跟着新日志滚到底。</summary>
public partial class DiagPage : UserControl
{
    private bool _scrollPending;

    public DiagPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is DiagViewModel vm) vm.Lines.CollectionChanged += (_, _) => ScrollToEndLater();
        };
        IsVisibleChanged += (_, _) => ScrollToEndLater();
    }

    private void ScrollToEndLater()
    {
        if (_scrollPending || !IsVisible) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(() => { _scrollPending = false; LogScroll.ScrollToEnd(); }, DispatcherPriority.Background);
    }
}
