using System.Windows;
using GVT.App.Services;

namespace GVT.App;

/// <summary>主窗口给各页面 ViewModel 提供的服务（IShell）。Toast 在 MainWindow.xaml.cs。</summary>
public partial class MainWindow
{
    Window IShell.Owner => this;

    bool IShell.EngineRunning => _host.Running;

    void IShell.Navigate(string page)
        => (page switch
        {
            "setup" => NavSetup, "voice" => NavVoice, "terms" => NavTerms, "soundboard" => NavSoundboard,
            "overlay" => NavOverlay, "settings" => NavSettings, "diag" => NavDiag, _ => NavHome,
        }).IsChecked = true;
}
