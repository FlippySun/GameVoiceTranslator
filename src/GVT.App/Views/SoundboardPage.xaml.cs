using System.Windows;
using System.Windows.Controls;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>语音包页面。拖文件进来属于界面操作，在这里转给 ViewModel。</summary>
public partial class SoundboardPage : UserControl
{
    public SoundboardPage() => InitializeComponent();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && DataContext is SoundboardViewModel vm) vm.AddFiles(files);
    }
}
