using GVT.App.ViewModels;
using GVT.Core.Config;
using GVT.Core.Soundboard;

namespace GVT.App;

/// <summary>语音包页面（界面和逻辑在 Views/SoundboardPage、ViewModels/SoundboardViewModel）。</summary>
public partial class MainWindow
{
    private SoundboardViewModel _soundboardVm = null!;

    private void InitSoundboard()
    {
        var store = new SoundboardStore(AppConfig.ConfigDirectory, System.IO.Path.Combine(AppContext.BaseDirectory, "soundboard"));
        _soundboardVm = new SoundboardViewModel(_services, store);
        PageSoundboard.DataContext = _soundboardVm;
    }

    private void RefreshSoundboardLanguage() => _soundboardVm.RefreshLanguage();
}
