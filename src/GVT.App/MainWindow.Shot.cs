using GVT.App.Services;
using System.IO;
using System.Windows;
using System.Windows.Media;
using GVT.App.ViewModels;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Localization;
using GVT.Core.Pipeline;
using GVT.Core.Setup;
using Microsoft.Web.WebView2.Core;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>
/// 调试截图（--shot 目录）：把每个页面、弹窗、浮窗和轮盘存成 PNG 后退出。只截本程序自己的界面，不截屏。
/// --size 宽x高 指定窗口大小；--only home,data 只截这几个页面。
/// </summary>
public partial class MainWindow
{
    private static string? Argument(string name)
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private async Task ShootAllAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        await _webReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // 按指定窗口大小截图（检查宽窄两种布局）
        if (Argument("--size")?.Split('x') is [var sw, var sh]) { Width = double.Parse(sw); Height = double.Parse(sh); }
        await Task.Delay(1500);

        async Task Shot(string name, int delay = 700)
        {
            await Task.Delay(delay);
            await using var fs = File.Create(Path.Combine(dir, name + ".png"));
            await View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        }

        if (Environment.GetCommandLineArgs().Contains("--demo")) _data.ShowDemo();

        if (Argument("--only") is { } only)
        {
            foreach (var page in only.Split(','))
            {
                if (page == "splash")
                {
                    // 启动动画：重新加载网页，按时间点抓几帧
                    _shell.SkipIntro = false;
                    var ready = new TaskCompletionSource();
                    void Loaded() => ready.TrySetResult();
                    _bridge.Ready += Loaded;
                    View.CoreWebView2.Reload();
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    _bridge.Ready -= Loaded;
                    int frame = 0, last = 0;
                    foreach (var at in new[] { 250, 650, 1080, 1460, 1840, 2200 })
                    {
                        await Shot($"splash{++frame}", at - last);
                        last = at;
                    }
                    _shell.SkipIntro = true;
                    continue;
                }
                // 录介绍动图用：网页发 story 消息时演一段对话
                if (page == "story") { _bridge.On("story", a => { _ = PlayStoryAsync(); }); continue; }
                // 录启动动画用：之后网页重新加载时会放动画
                if (page == "intro") { _shell.SkipIntro = false; continue; }
                // 交互检查用：界面开着不退出，让调试工具连进来操作
                if (page == "hold") { await Task.Delay(TimeSpan.FromMinutes(5)); continue; }
                Navigate(page);
                await Shot(page, 1200);
            }
            Close();
            return;
        }

        foreach (var page in Pages)
        {
            Navigate(page);
            await Shot(page, page == "data" ? 1500 : 900);
        }

        // 语音轮盘：选中右上那一格
        _wheel ??= new WheelWindow();
        _wheel.Open(GVT.Core.Soundboard.WheelSelector.Pick(_soundboardVm.Store.Clips, null), null);
        _wheel.MoveMouse(150, -150);
        await Task.Delay(400);
        SavePng(_wheel, Path.Combine(dir, "wheel.png"));
        _wheel.Dismiss();

        Navigate("voice");
        await Task.Delay(500);
        Ui("scroll", "bottom");
        await Shot("voice-bottom");
        _voiceVm.ShowReceive = true;
        Ui("scroll", "top");
        await Shot("voice-receive");
        _voiceVm.ShowReceive = false;
        await Task.Delay(300);
        foreach (var (step, file) in new[] { (CloneStep.Recording, "voice-clone-recording"), (CloneStep.Review, "voice-clone-review") })
        {
            var before = _voiceVm.Clone.Step;
            _voiceVm.Clone.ShowDemo(step);
            Ui("scroll", "clone");
            await Shot(file);
            _voiceVm.Clone.Step = before;
        }

        Navigate("terms");
        _termsVm.OpenEditor(null, new GlossaryEntry { En = "Cardinal", KeepOriginal = true, Category = "武器", EnAliases = { "the Cardinal" } }, T("新增术语"));
        await Shot("terms-edit", 900);
        _termsVm.EditorOpen = false;
        // 社区术语包、改进建议（演示数据，不联网）
        _termsVm.Community.ShowDemo(new[]
        {
            new PackIndexEntry { Id = "overwatch", Name = "守望先锋（Overwatch）", Game = "守望先锋", Version = "2026.12.22", Author = "游戏双译", Entries = 205, Callouts = 63, Description = "英雄国服名、大招和关键技能、地图、交大招和切后排等说法。" },
            new PackIndexEntry { Id = "rainbow6", Name = "彩虹六号：围攻", Game = "彩虹六号", Version = "2026.12.22", Author = "游戏双译", Entries = 186, Callouts = 61, Description = "干员代号和中文外号、专属装置、攻防说法、地图。" },
        });
        await Shot("terms-community");
        _termsVm.Community.IsOpen = false;
        _termsVm.Suggestions.Open();
        await Shot("terms-suggestions");
        _termsVm.Suggestions.IsOpen = false;
        _termsVm.Players.Open();
        _termsVm.Players.Me.Id = "NightOwl";
        _termsVm.Players.Me.Aliases = "Owl";
        _termsVm.Players.Mates[0] = new PlayerRow { Id = "Wang_Iron", ZhNames = "老王", Aliases = "Wang" };
        _termsVm.Players.Mates.Add(new PlayerRow { Id = "Bluebird77", ZhNames = "蓝鸟" });
        await Shot("terms-players");
        _termsVm.Players.IsOpen = false;

        Navigate("home");
        ShowUpdateBanner(new GVT.Core.Maintenance.ReleaseInfo(new Version(9, 9, 9), "v9.9.9", "9.9.9",
            "## 新功能\n- **术语包**：按游戏切换\n- 对话记录里可以直接纠错", "", "GameVoiceTranslator-Setup-9.9.9.exe", "", 0, ""));
        _shell.Update.NotesOpen = true;
        await Shot("update");
        _shell.Update.IsOpen = false;

        if (_timeline.Items.FirstOrDefault(i => i.IsMate && i.Id == 1) is { } item)
        {
            OpenFeedback(item);
            _shell.Feedback.Types[1].Checked = true;
            _shell.Feedback.TermOpen = true;
            _shell.Feedback.TermWord = "cracked";
            await Shot("feedback");
            _shell.Feedback.IsOpen = false;
            OpenSpeakerPopup(item);
            await Shot("speaker");
            _shell.Speaker.IsOpen = false;
        }

        await ShootSessionSummaryAsync(Shot);
        _whatsNewVm.ShowLatest();
        await Shot("whatsnew");
        _whatsNewVm.IsOpen = false;
        ShowReviewDemo();
        await Shot("review");
        _review.CloseCommand.Execute(null);
        _review.OpenSample();
        await Shot("review-sample");
        _review.CloseCommand.Execute(null);

        await Task.Delay(300);
        if (Environment.GetCommandLineArgs().Contains("--edit")) { _overlay.SetEditMode(true); await Task.Delay(400); }
        SavePng(_overlay, Path.Combine(dir, "float.png"));
        if (_overlay.Toolbar is { IsVisible: true } tb) SavePng(tb, Path.Combine(dir, "toolbar.png"));

        await ShootShellAsync(Shot);

        // 历史记录：选局对话框、打开后的对话
        Navigate("home");
        OpenHistory();
        await Shot("history");
        if (_shell.History.Sessions.Count > 0)
        {
            _shell.History.Sessions[0].OpenCommand.Execute(null);
            await Shot("history-loaded", 2000);
        }
        _shell.History.IsOpen = false;

        // 三种风格 × 深浅色
        foreach (var style in Styles)
            foreach (var mode in new[] { "dark", "light" })
            {
                (_shell.UiStyle, _shell.UiMode) = (style, mode);
                ApplyWindowBackground();
                Navigate("home");
                await Shot($"theme-{style}-{mode}");
                Navigate("data");
                await Shot($"theme-{style}-{mode}-data", 1200);
            }
        (_shell.UiStyle, _shell.UiMode) = ("glass", "dark");
        ApplyWindowBackground();
        Navigate("home");
        Ui("palette");
        await Shot("palette");
        Ui("escape");

        // 运行中切换界面语言：已经打开的页面和对话卡片要跟着变
        var from = Loc.Instance.Language;
        foreach (var (code, _) in Loc.Languages.Where(l => l.Code != from))
        {
            _settingsVm.SetLanguageCommand.Execute(code);
            foreach (var page in Pages)
            {
                Navigate(page);
                await Shot($"switched-{page}-{code}");
            }
        }
        Close();
    }

    /// <summary>介绍动图里的一小段对话：我说一句、队友回一句、我再应一声，音量、状态和译文跟着走。</summary>
    private async Task PlayStoryAsync()
    {
        var random = new Random(7);
        void Emit(string channel, long id, SubtitleKind kind, string text, bool asked = false)
            => _timeline.Apply(new SubtitleEvent(channel, id, kind, text, DateTime.Now) { AskedYou = asked });
        void State(bool sending = false, bool receiving = false) { _homeVm.ShowDemoRunning(sending, receiving); UpdateSideStatus(); }

        State();
        _timeline.Clear();
        Emit("接收", 101, SubtitleKind.Source, "Copy that, I'm holding the stairs.");
        Emit("接收", 101, SubtitleKind.Translation, "收到，我守楼梯。");
        await Task.Delay(900);

        async Task Talk(string channel, long id, string text, double seconds, string draft = "")
        {
            var mate = channel == "接收";
            State(!mate, mate);
            var steps = (int)(seconds * 16);
            for (var i = 0; i < steps; i++)
            {
                var db = -34 + 22 * Math.Max(0, Math.Sin(i * 0.75)) * (0.5 + random.NextDouble() / 2) + 8 * random.NextDouble();
                _bridge.Send("levels", new { mic = mate ? -90 : db, source = mate ? db : -90 });
                var k = (i + 1.0) / steps;
                Emit(channel, id, SubtitleKind.Partial, text[..Math.Max(1, (int)(text.Length * k))]);
                if (draft != "" && k > 0.55) Emit(channel, id, SubtitleKind.Draft, draft);
                await Task.Delay(50);
            }
            _bridge.Send("levels", new { mic = -90.0, source = -90.0 });
            Emit(channel, id, SubtitleKind.Source, text);
            State();
            await Task.Delay(350);
        }

        await Talk("发送", 102, "对面二楼有个狙，先别露头", 2.2);
        Emit("发送", 102, SubtitleKind.Translation, "Sniper on the second floor. Don't peek yet.");
        Emit("发送", 102, SubtitleKind.Playing, "");
        await Task.Delay(700);
        await Talk("接收", 103, "I'm cracked, can you throw me a smoke?", 2.3, "我护甲碎了，");
        Emit("接收", 103, SubtitleKind.Translation, "我护甲碎了，能给我扔个烟吗？", asked: true);
        Emit("接收", 103, SubtitleKind.Speaker, "A");
        await Task.Delay(800);
        await Talk("发送", 104, "收到，烟来了", 1.2);
        Emit("发送", 104, SubtitleKind.Translation, "Copy, smoke out.");
        Emit("发送", 104, SubtitleKind.Playing, "");
    }

    /// <summary>本局总结：先是刚弹出的样子，再是生成了总结的样子。</summary>
    private async Task ShootSessionSummaryAsync(Func<string, int, Task> shot)
    {
        var start = DateTime.Now.AddMinutes(-83);
        var report = new SessionReport(start);
        foreach (var (ch, outcome, ms) in new[] { ("接收", "done", 1100.0), ("接收", "done", 1200.0), ("接收", "backchannel", 0), ("接收", "already-target", 0), ("发送", "done", 1000.0) })
            report.Add(new LatencyRecord { Channel = ch, Outcome = outcome, EndToPlayMs = outcome == "done" ? ms : null });
        var ended = new EndedSession(report, report.Build(DateTime.Now, 1.84, 3), "", start, DateTime.Now, report.Session, 1.84, 3);
        var lines = new List<TranscriptLine> { new(start, false, T("队友"), "Two on the roof.", "楼顶有两个人。", "") };
        _sessionVm.Open(ended, lines);
        await shot("report", 700);
        _sessionVm.Open(ended, lines, Loc.Instance.IsChinese
            ? "本局经过\n在加油站一带交火，多次被楼顶的人压制，最后从北侧撤离。\n队友说了什么\n队友提醒楼顶有两个人，让你绕后；有一次要你过去扶他。\n可以记一下\nI'm cracked：我护甲碎了。\nPush them：压上去打。"
            : "What happened\nFighting around the gas station, pinned from the roof a few times, then out through the north side.\nWhat teammates said\nTwo enemies on the roof, asked you to flank; once asked for a revive.\nWorth remembering\nI'm cracked: my armour is broken.");
        await shot("report-summary", 700);
        _sessionVm.Close();
    }

    /// <summary>新用户引导相关的几个状态（模拟没装声卡、没配 Key）。</summary>
    private async Task ShootShellAsync(Func<string, int, Task> shot)
    {
        Navigate("setup");
        _setupVm.RefreshKeyStatus(false);
        _setupVm.UpdateEnvStatus(new EnvironmentCheck.DriverState(false, true));
        await shot("setup-missing", 700);
        _setupVm.RefreshKeyStatus();
        _setupVm.LoadDevices();

        Navigate("home");
        var fakeCfg = new AppConfig();
        var issues = EnvironmentCheck.Run(fakeCfg, hasApiKey: false, render: new[] { "扬声器 (USB Audio)" }, capture: new[] { "麦克风 (USB Audio)" }, defaultRender: "扬声器 (USB Audio)", defaultCapture: "麦克风 (USB Audio)");
        ShowNotice("danger", T("还不能开始翻译"), T("发现 {0} 个问题，处理好后再点开始：", issues.Count), issues.Select(ToRow).ToList(), preflight: false);
        await shot("notice", 700);
        ShowInstalledNotice(T("虚拟声卡已装好，软件里的设备也已自动选好。"));
        await shot("notice-installed", 500);
        ShowServiceProblems(ServiceCheck.Summarize([(T("翻译"), FailureKind.Arrears, "")]), starting: true);
        await shot("notice-arrears", 500);
        ShowServiceProblems(ServiceCheck.Summarize([(T("翻译"), FailureKind.None, ""), (T("给队友的译音"), FailureKind.Other, "InvalidParameter: TTS speak operation failed")]), starting: true);
        await shot("notice-voice", 500);
        HideNotice();
        for (int i = 0; i < 3; i++)
        {
            _soundCheck.ShowDemo(i);
            await shot("soundcheck" + (i + 1), 500);
        }
        _soundCheck.Close();

        ShowCloseDialog();
        await shot("close", 500);
        HideCloseDialog();

        Ui("budget");
        await shot("budget", 600);
        Ui("escape");
    }

    // ---------- 原生窗口（浮窗、轮盘）的截图 ----------

    // 只取元素自身的布局区域：收起的控件会带着旧位置，按内容范围取会把整张图缩小
    private static VisualBrush LayoutBrush(FrameworkElement el) => new(el) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, el.ActualWidth, el.ActualHeight) };

    private static void SavePng(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x44, 0x38)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(LayoutBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
