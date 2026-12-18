using System.Windows;

namespace GVT.App;

/// <summary>主窗口给各页面 ViewModel 提供的服务（IShell）。Toast 在 MainWindow.xaml.cs。</summary>
public partial class MainWindow
{
    Window GVT.App.Services.IShell.Owner => this;

    bool GVT.App.Services.IShell.EngineRunning => _engine != null;

    void GVT.App.Services.IShell.Navigate(string page)
        => (page switch
        {
            "setup" => NavSetup, "voice" => NavVoice, "terms" => NavTerms, "soundboard" => NavSoundboard,
            "overlay" => NavOverlay, "settings" => NavSettings, "diag" => NavDiag, _ => NavHome,
        }).IsChecked = true;
}
