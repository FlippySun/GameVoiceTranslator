using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Models;
using GVT.App.Services;
using GVT.Core.Config;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>游戏内浮窗需要给设置页做的事（由 OverlayWindow 实现）。</summary>
public interface IOverlayControl
{
    bool IsVisible { get; }
    void Show();
    void Hide();
    void ToggleEditMode();
    void ApplyStyle();
}

/// <summary>快捷键列表里的一行。</summary>
public sealed class HotkeyRow : Observable
{
    private string _display = "";
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string Display { get => _display; set => Set(ref _display, value); }
}

/// <summary>浮窗与快捷键页。</summary>
public sealed partial class OverlayViewModel : PageViewModel
{
    /// <summary>“停留时间”滑块拖到头 = 一直保留（配置里记 0）。</summary>
    public const double HoldForever = 125;

    private readonly IOverlayControl _overlay;
    private HotkeyRow? _rebinding;

    public OverlayViewModel(AppServices services, IOverlayControl overlay) : base(services)
    {
        _overlay = overlay;
        Sync();
        LoadHotkeys();
    }

    /// <summary>快捷键改了（控制台提示、语音轮盘说明要跟着变）。</summary>
    public event Action? HotkeysChanged;

    /// <summary>“边听边出译文”改了：正在翻译的话下一句生效。</summary>
    public event Action<bool>? DraftSubtitlesChanged;

    [ObservableProperty] private bool _draftSubtitles;
    [ObservableProperty] private bool _visible;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontText))]
    private double _fontSize;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpacityText))]
    private double _opacity;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldText))]
    private double _hold;
    [ObservableProperty] private bool _showOriginal;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditButtonText))]
    private bool _editing;

    public string FontText => $"{FontSize:F0}";
    public string OpacityText => $"{Opacity * 100:F0}%";
    public string HoldText => Hold >= HoldForever ? T("一直保留") : T("{0} 秒", Hold.ToString("F0"));
    public string EditButtonText => Editing ? T("完成并锁定") : T("调整位置和大小");
    public string EditHint => T("按 {0} 进入编辑，再按一次锁定", KeyNames.Of(S.Config.Hotkeys.OverlayEdit));

    public ObservableCollection<HotkeyRow> Rows { get; } = new();

    /// <summary>从配置重新读一遍（浮窗工具栏、托盘改过之后）。</summary>
    public void Sync()
    {
        Loading = true;
        try
        {
            var o = S.Config.Overlay;
            Visible = o.Visible;
            FontSize = o.FontSize;
            Opacity = o.Opacity;
            Hold = o.HoldSeconds <= 0 ? HoldForever : Math.Min(o.HoldSeconds, HoldForever - 5);
            ShowOriginal = o.ShowOriginal;
            DraftSubtitles = S.Config.Receive.DraftSubtitles;
        }
        finally { Loading = false; }
    }

    partial void OnDraftSubtitlesChanged(bool value)
    {
        if (Loading) return;
        S.Config.Receive.DraftSubtitles = value;
        S.SaveConfig();
        DraftSubtitlesChanged?.Invoke(value);
    }

    partial void OnVisibleChanged(bool value)
    {
        if (Loading) return;
        S.Config.Overlay.Visible = value;
        if (value) _overlay.Show(); else _overlay.Hide();
        S.Config.Save();
    }

    partial void OnFontSizeChanged(double value) => Style(o => o.FontSize = Math.Round(value));
    partial void OnOpacityChanged(double value) => Style(o => o.Opacity = Math.Round(value, 2));
    partial void OnHoldChanged(double value) => Style(o => o.HoldSeconds = value >= HoldForever ? 0 : value);
    partial void OnShowOriginalChanged(bool value) => Style(o => o.ShowOriginal = value);

    private void Style(Action<OverlayConfig> change)
    {
        if (Loading) return;
        change(S.Config.Overlay);
        _overlay.ApplyStyle();
        S.SaveConfig();
    }

    /// <summary>进入 / 退出编辑（按钮和快捷键）；浮窗没开的话先打开。</summary>
    [RelayCommand]
    public void ToggleEdit()
    {
        if (!_overlay.IsVisible) { _overlay.Show(); Visible = true; }
        _overlay.ToggleEditMode();
    }

    /// <summary>浮窗进入 / 退出了编辑模式。</summary>
    public void OnEditModeChanged(bool editing)
    {
        Editing = editing;
        if (editing) return;
        S.Config.Save();
        S.Shell.Toast(T("浮窗位置和大小已保存"));
    }

    // ---------- 快捷键 ----------

    public void LoadHotkeys()
    {
        _rebinding = null;
        Rows.Clear();
        void Row(string key, string title, string desc)
            => Rows.Add(new HotkeyRow { Key = key, Title = title, Description = desc, Display = KeyNames.Of(Get(key)) });
        Row(nameof(HotkeyConfig.PushToTalk), T("按住说话"), S.Config.Languages.SendsOriginalVoice
            // 队友和我说同一种语言：按住就是发原声，没有翻译和取消这一步
            ? T("按住时直接发送你的原声（不翻译），松开后记进控制台和历史")
            : S.Config.Send.DoubleTapCancel
                ? T("按住录音，松开后翻译并发送；松开后快速双击可取消")
                : T("按住录音，松开后翻译并发送"));
        Row(nameof(HotkeyConfig.CancelSentence), T("取消本句"), T("丢弃正在录的和还没发出的译音（已播出的无法撤回）"));
        Row(nameof(HotkeyConfig.ToggleSend), T("停止 / 恢复发送"), T("立即静音虚拟麦克风，清空待发内容"));
        Row(nameof(HotkeyConfig.HoldRawVoice), T("按住说原声（不翻译）"), T("按住时直接发送你的原声，译音暂停；松开后继续播，并把你说的话记进控制台和历史。"));
        Row(nameof(HotkeyConfig.HoldOriginal), T("按住听原声"), T("暂停翻译播报，队友原声恢复正常音量"));
        Row(nameof(HotkeyConfig.ReplayLast), T("重播上一句译音"), T("只在自己耳机里重播，不会发给队友"));
        Row(nameof(HotkeyConfig.ToggleReceive), T("停止 / 恢复翻译播报"), T("队友原声照常能听到"));
        Row(nameof(HotkeyConfig.FlagLast), T("刚才那句不对"), T("标记最近一句（响提示音），停止后在复盘中处理"));
        Row(nameof(HotkeyConfig.SoundWheel), T("语音包轮盘"), T("按住打开轮盘，滑动选择后松开发送；停在中间松开为取消或停止。游戏视角会略有移动。"));
        Row(nameof(HotkeyConfig.OverlayEdit), T("编辑浮窗"), T("可拖动、缩放并调整样式，再按一次锁定"));
    }

    private string Get(string prop) => (string)typeof(HotkeyConfig).GetProperty(prop)!.GetValue(S.Config.Hotkeys)!;
    private void Set(string prop, string value) => typeof(HotkeyConfig).GetProperty(prop)!.SetValue(S.Config.Hotkeys, value);

    [RelayCommand]
    private void Rebind(HotkeyRow row)
    {
        if (_rebinding != null) _rebinding.Display = KeyNames.Of(Get(_rebinding.Key));
        _rebinding = row;
        row.Display = T("请按下新按键…");
    }

    /// <summary>正在改键时，下一次按下的键就是新键。返回 true = 这个按键已经用掉了。</summary>
    public bool HandleRebind(string name, bool down)
    {
        if (_rebinding == null) return false;
        if (!down) return true;
        if (name == "Escape")
        {
            _rebinding.Display = KeyNames.Of(Get(_rebinding.Key));
            _rebinding = null;
            return true;
        }
        // 同一个键不能绑两个动作
        foreach (var r in Rows.Where(r => r != _rebinding && RawInputHotkeys.Matches(Get(r.Key), name)))
        {
            Set(r.Key, "");
            r.Display = KeyNames.Of("");
        }
        Set(_rebinding.Key, name);
        _rebinding.Display = KeyNames.Of(name);
        _rebinding = null;
        S.Config.Save();
        RaiseHotkeys();
        return true;
    }

    [RelayCommand]
    private void Reset()
    {
        S.Config.Hotkeys = new HotkeyConfig();
        S.Config.Save();
        LoadHotkeys();
        RaiseHotkeys();
        S.Shell.Toast(T("快捷键已恢复默认"));
    }

    private void RaiseHotkeys()
    {
        OnPropertyChanged(nameof(EditHint));
        HotkeysChanged?.Invoke();
    }

    public override void RefreshLanguage()
    {
        LoadHotkeys();
        foreach (var name in new[] { nameof(HoldText), nameof(EditButtonText), nameof(EditHint) }) OnPropertyChanged(name);
    }
}
