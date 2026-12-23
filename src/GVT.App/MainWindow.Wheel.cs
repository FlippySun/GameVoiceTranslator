using System.Windows.Threading;
using GVT.Core.Pipeline;
using GVT.Core.Soundboard;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>语音轮盘：按住快捷键弹出，滑动鼠标选一段，松手发给队友。翻译开没开都能用。</summary>
public partial class MainWindow
{
    private WheelWindow? _wheel;
    /// <summary>按键松开的消息没收到时（切到了系统权限弹窗等），过一会儿自己收起，不发送。</summary>
    private DispatcherTimer? _wheelTimeout;

    /// <summary>这个按键是不是轮盘键；是的话顺手处理掉。</summary>
    private bool HandleWheelKey(string name, bool down)
    {
        if (!RawInputHotkeys.Matches(_cfg.Hotkeys.SoundWheel, name)) return false;
        if (down) OpenWheel(); else CloseWheel(send: true);
        return true;
    }

    private void OpenWheel()
    {
        var clips = WheelSelector.Pick(_soundboardVm.Store.Clips, _cfg.Soundboard.WheelIds);
        if (clips.Count == 0) { Toast(T("轮盘上还没有语音，到“语音包”页面选几段")); return; }
        _wheel ??= new WheelWindow();
        _wheel.Open(clips, SoundboardPlayer.PlayingId);
        if (_hotkeys != null) _hotkeys.MouseMoved += _wheel.MoveMouse;
        if (_wheelTimeout == null)
        {
            _wheelTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _wheelTimeout.Tick += (_, _) => CloseWheel(send: false);
        }
        _wheelTimeout.Start();
    }

    private void CloseWheel(bool send)
    {
        if (_wheel is not { IsOpen: true }) return;
        _wheelTimeout?.Stop();
        if (_hotkeys != null) _hotkeys.MouseMoved -= _wheel.MoveMouse;
        var picked = _wheel.Dismiss();
        if (!send) return;
        // 在中间松手：正在放的话停掉，没在放就是取消。选中正在放的那段则从头再放一遍
        SoundboardPlayer.Stop();
        if (picked != null) _ = PlayFromWheelAsync(picked);
    }

    private async Task PlayFromWheelAsync(SoundClip clip)
    {
        try { await SoundboardPlayer.ToggleAsync(_cfg, _soundboardVm.Store, clip); }
        catch (Exception ex) { Log.Warn("语音轮盘播放失败：" + ex.Message); Toast(T("播放失败：") + ex.Message); }
    }
}
