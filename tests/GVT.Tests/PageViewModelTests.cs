using System.Globalization;
using System.Windows.Data;
using System.Windows.Threading;
using GVT.App.Controls;
using GVT.App.Models;
using GVT.App.Services;
using GVT.App.ViewModels;
using GVT.Core.Config;

namespace GVT.Tests;

/// <summary>控制台、设备与接入、浮窗与快捷键、设置这几页：界面上的选项怎么读进来、写回去。</summary>
public class PageViewModelTests
{
    private sealed class Shell : IShell
    {
        public List<string> Toasts { get; } = new();
        public void Toast(string text) => Toasts.Add(text);
        public System.Windows.Window Owner => null!;
        public bool EngineRunning => false;
        public void Navigate(string page) { }
    }

    private sealed class Overlay : IOverlayControl
    {
        public bool IsVisible { get; private set; }
        public int Styled { get; private set; }
        public int EditToggles { get; private set; }
        public void Show() => IsVisible = true;
        public void Hide() => IsVisible = false;
        public void ToggleEditMode() => EditToggles++;
        public void ApplyStyle() => Styled++;
    }

    private static AppServices Services(AppConfig cfg, Shell? shell = null)
        => new(cfg, new TermStore(AppConfig.ConfigDirectory), shell ?? new Shell(), debounceSave: false);

    [Fact]
    public void Setup_page_shows_saved_options_and_writes_them_back()
    {
        var cfg = new AppConfig();
        cfg.Send.Gate = GateMode.VoiceActivity;
        cfg.Send.HoldBeforeSendMs = 900; // 不在档位上：取最近的 1000
        cfg.DashScope.LlmModel = TranslationStyles.Balanced;
        cfg.Receive.AsrModel = "qwen3-asr-flash-realtime";
        cfg.Send.AsrModel = "fun-asr-realtime";
        cfg.Receive.SpeakerId = true;

        var vm = new SetupViewModel(Services(cfg));

        Assert.Equal(GateMode.VoiceActivity, vm.Gate);
        Assert.Equal(1000, vm.HoldMs);
        Assert.Equal(TranslationSpeed.Balanced, vm.Speed);
        Assert.True(vm.RecvQwen3);
        Assert.False(vm.SendQwen3);
        Assert.True(vm.SpeakerId); // 以前这个开关从不读配置
        Assert.False(vm.Edited);
        Assert.False(vm.StreamEnabled);

        vm.Gate = GateMode.PushToTalk;
        vm.Speed = TranslationSpeed.Fast;
        Assert.True(vm.Edited);
        Assert.True(vm.StreamEnabled);
        Assert.Equal(GateMode.VoiceActivity, cfg.Send.Gate); // 还没点开始：配置不动

        vm.Apply();
        Assert.Equal(GateMode.PushToTalk, cfg.Send.Gate);
        Assert.Equal(TranslationStyles.Fast, cfg.DashScope.LlmModel);
        Assert.Equal(1000, cfg.Send.HoldBeforeSendMs);
        Assert.True(cfg.Receive.SpeakerId);
        Assert.False(vm.Edited);
    }

    [Fact]
    public void Setup_page_keeps_device_settings_when_the_device_list_was_never_read()
    {
        var cfg = new AppConfig();
        cfg.Send.MicDevice = "我的麦克风";
        var vm = new SetupViewModel(Services(cfg));

        vm.Apply();

        Assert.Equal("我的麦克风", cfg.Send.MicDevice);
    }

    [Fact]
    public void Double_tap_cancel_takes_effect_immediately()
    {
        var cfg = new AppConfig();
        cfg.Send.DoubleTapCancel = true;
        var vm = new SetupViewModel(Services(cfg));
        var raised = 0;
        vm.DoubleTapChanged += () => raised++;

        vm.DoubleTapCancel = false;

        Assert.False(cfg.Send.DoubleTapCancel);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Overlay_sliders_write_the_config_and_restyle_the_overlay()
    {
        var cfg = new AppConfig();
        cfg.Overlay.HoldSeconds = 0; // 一直保留
        cfg.Overlay.Visible = false;
        var overlay = new Overlay();
        var vm = new OverlayViewModel(Services(cfg), overlay);

        Assert.Equal(OverlayViewModel.HoldForever, vm.Hold);
        Assert.Equal(0, overlay.Styled); // 打开页面本身不改样式

        vm.FontSize = 21.4;
        vm.Hold = 30;
        Assert.Equal(21, cfg.Overlay.FontSize);
        Assert.Equal(30, cfg.Overlay.HoldSeconds);
        Assert.Equal(2, overlay.Styled);

        vm.Hold = OverlayViewModel.HoldForever;
        Assert.Equal(0, cfg.Overlay.HoldSeconds);

        vm.Visible = true;
        Assert.True(overlay.IsVisible);
        Assert.True(cfg.Overlay.Visible);
    }

    [Fact]
    public void Edit_hotkey_opens_the_overlay_first_when_it_is_off()
    {
        var cfg = new AppConfig();
        cfg.Overlay.Visible = false;
        var overlay = new Overlay();
        var vm = new OverlayViewModel(Services(cfg), overlay);

        vm.ToggleEdit();

        Assert.True(overlay.IsVisible);
        Assert.True(vm.Visible);
        Assert.Equal(1, overlay.EditToggles);
    }

    [Fact]
    public void Rebinding_moves_the_key_and_frees_the_action_that_had_it()
    {
        var cfg = new AppConfig();
        var vm = new OverlayViewModel(Services(cfg), new Overlay());
        var changed = 0;
        vm.HotkeysChanged += () => changed++;
        var talk = vm.Rows.Single(r => r.Key == nameof(HotkeyConfig.PushToTalk));
        var replay = cfg.Hotkeys.ReplayLast;

        Assert.False(vm.HandleRebind("A", true)); // 没在改键：按键照常处理
        vm.RebindCommand.Execute(talk);
        Assert.True(vm.HandleRebind(replay, false)); // 松开不算
        Assert.True(vm.HandleRebind(replay, true));

        Assert.Equal(replay, cfg.Hotkeys.PushToTalk);
        Assert.Equal("", cfg.Hotkeys.ReplayLast);
        Assert.Equal(replay, talk.Display);
        Assert.Equal(1, changed);

        vm.RebindCommand.Execute(talk);
        Assert.True(vm.HandleRebind("Escape", true));
        Assert.Equal(replay, cfg.Hotkeys.PushToTalk);

        vm.ResetCommand.Execute(null);
        Assert.Equal(new HotkeyConfig().PushToTalk, cfg.Hotkeys.PushToTalk);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Settings_page_reads_and_writes_the_config()
    {
        var cfg = new AppConfig();
        cfg.General.CloseAction = CloseAction.Exit;
        cfg.Debug.LogsMaxMb = 777; // 手改过的值：按默认档显示，不改配置
        var shell = new Shell();
        var vm = new SettingsViewModel(Services(cfg, shell), () => null);

        Assert.Equal(CloseAction.Exit, vm.CloseAction);
        Assert.Equal(500, vm.LogsMaxMb);
        Assert.Equal(777, cfg.Debug.LogsMaxMb);

        vm.CloseAction = CloseAction.MinimizeToTray;
        vm.SaveAudio = true;
        Assert.Equal(CloseAction.MinimizeToTray, cfg.General.CloseAction);
        Assert.True(cfg.Debug.SaveUtteranceAudio);
        Assert.Single(shell.Toasts);
    }

    [Fact]
    public void Home_page_switches_start_from_the_saved_config_and_save_changes()
    {
        var cfg = new AppConfig();
        cfg.Send.Enabled = false;
        cfg.Receive.ListenMode = ReceiveListenMode.Both;
        var host = new EngineHost(cfg, Dispatcher.CurrentDispatcher);
        var vm = new HomeViewModel(Services(cfg), host, new TimelineStore());

        Assert.False(vm.SendOn);
        Assert.True(vm.ReceiveOn);
        Assert.Equal(ReceiveListenMode.Both, vm.ListenMode);
        Assert.True(vm.TimelineEmpty);

        vm.SendOn = true;
        vm.ReceiveOn = false;
        vm.ListenMode = ReceiveListenMode.TranslationFirst;

        Assert.True(cfg.Send.Enabled);
        Assert.False(cfg.Receive.Enabled);
        Assert.Equal(ReceiveListenMode.TranslationFirst, cfg.Receive.ListenMode);
    }

    [Fact]
    public void Home_page_volume_sliders_start_from_the_saved_config_and_save_changes()
    {
        var cfg = new AppConfig();
        cfg.Send.OutputVolume = 0.4f;
        var host = new EngineHost(cfg, Dispatcher.CurrentDispatcher);
        var vm = new HomeViewModel(Services(cfg), host, new TimelineStore());

        Assert.Equal(0.4, vm.SendVolume, 2);
        Assert.Equal(1.0, vm.ReceiveVolume, 2);

        vm.SendVolume = 1.5;
        vm.ReceiveVolume = 0.2000000001;

        Assert.Equal(1.5f, cfg.Send.OutputVolume);
        Assert.Equal(0.2f, cfg.Receive.TranslationVolume);
        Assert.Equal(1.5f, AppConfig.LoadOrCreate().Send.OutputVolume);
    }

    /// <summary>页面上的单选按钮都靠这个转换器：枚举、数字、bool 三种值都要能写回去。</summary>
    [Fact]
    public void Segment_buttons_convert_enum_number_and_bool_values()
    {
        var c = new EnumEquals();
        var inv = CultureInfo.InvariantCulture;

        Assert.Equal(true, c.Convert(GateMode.PushToTalk, typeof(bool), "PushToTalk", inv));
        Assert.Equal(true, c.Convert(500, typeof(bool), "500", inv));
        Assert.Equal(true, c.Convert(false, typeof(bool), "False", inv));
        Assert.Equal(GateMode.VoiceActivity, c.ConvertBack(true, typeof(GateMode), "VoiceActivity", inv));
        Assert.Equal(1500, c.ConvertBack(true, typeof(int), "1500", inv));
        Assert.Equal(true, c.ConvertBack(true, typeof(bool), "True", inv));
        Assert.Same(Binding.DoNothing, c.ConvertBack(false, typeof(int), "0", inv));
    }
}
