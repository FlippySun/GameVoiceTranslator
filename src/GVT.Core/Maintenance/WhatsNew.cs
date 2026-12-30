using static GVT.Core.Localization.Loc;

namespace GVT.Core.Maintenance;

/// <summary>一条新功能：图标（Segoe 图标字体的字符）、名字、一句话说明。</summary>
public sealed record Highlight(string Icon, string Title, string Text);

public sealed record VersionHighlights(Version Version, IReadOnlyList<Highlight> Items);

/// <summary>
/// 更新后第一次打开时展示的“新功能”。每个版本只写用户能感觉到的几条，一条一句话；
/// 完整的改动见 CHANGELOG.md。发新版时在最前面加一项。
/// </summary>
public static class WhatsNew
{
    /// <summary>记录“看过哪一版”是从 1.0.9 开始的：没有记录的老配置按 1.0.8 算。</summary>
    private static readonly Version BeforeTracking = new(1, 0, 8);

    private static IReadOnlyList<VersionHighlights> All => new VersionHighlights[]
    {
        new(new Version(1, 1, 2), new Highlight[]
        {
            new("\uE771", T("界面全新设计"), T("三套风格、深浅色随时换，按 Ctrl+K 搜功能")),
            new("\uE76E", T("logo 和背景活了"), T("弧线会转、眼睛会看，背景光晕跟着你和队友的声音跳")),
            new("\uE9D9", T("新增数据页"), T("每天的花费、延迟和每局句数，一眼看清")),
            new("\uE774", T("支持俄语"), T("四个语种设置里都能选俄语，界面和游戏术语也有俄语")),
            new("\uE720", T("同音字认得出游戏词"), T("游戏词被识别成同音的别的字时，翻译仍按游戏词理解")),
            new("\uE8C1", T("翻译少出错"), T("动作、时间和游戏黑话翻得更准，没说的词不再自己补")),
        }),
        new(new Version(1, 1, 1), new Highlight[]
        {
            new("\uE8BD", T("长句边听边出译文"), T("队友话还没说完，浮窗就先出译文；淡色部分可能还会变")),
            new("\uE76E", T("译音带上情绪"), T("激动、生气、慌张、喊叫时，队友听到的声音也带上")),
            new("\uE724", T("长句分段发给队友"), T("打开“边说边翻”后，按着键说话时说完的分句就先发出去")),
        }),
        new(new Version(1, 1, 0), new Highlight[]
        {
            new("\uE774", T("中英日韩互相翻译"), T("在控制台上分别选：你说什么、队友听什么、队友说什么、你听什么")),
            new("\uE771", T("界面支持日语和韩语"), T("第一次打开跟随系统语言，之后以你选的为准")),
            new("\uE82D", T("术语补齐日语和韩语"), T("内置游戏术语包里的地图、角色、武器和常用报点")),
            new("\uE720", T("按住说原声更清楚"), T("音量对齐译音，长句后半句变轻时自动提起来，记录里看得到")),
            new("\uE767", T("音量滑块"), T("队友听到的和你听到的音量，都能在控制台上调")),
            new("\uE90F", T("问题修复"), T("说中文队友被误翻、术语误判、排队译音被丢、错误弹框")),
        }),
        new(new Version(1, 0, 9), new Highlight[]
        {
            new("\uE9D9", T("本局总结"), T("停止翻译后查看本局统计，可以导出对话记录、生成 AI 总结")),
            new("\uE720", T("个人音色升级"), T("分段录音、三个版本可选，默认使用高保真版")),
            new("\uE790", T("界面更简洁"), T("说明文字精简，页面布局重新整理")),
            new("\uE90F", T("问题修复"), T("“区分不同队友”等开关现在按保存的设置显示")),
        }),
    };

    /// <summary>上次看过 seen 这一版的用户，升到 current 后该看到哪些（新版本在前）。</summary>
    public static IReadOnlyList<VersionHighlights> Since(string seen, Version current)
    {
        var from = UpdateChecker.ParseVersion(seen) ?? BeforeTracking;
        return All.Where(v => v.Version > from && v.Version <= current).OrderByDescending(v => v.Version).ToList();
    }

    /// <summary>当前版本（或它之前最近一版）的新功能，在设置里再看一遍用。</summary>
    public static VersionHighlights? Latest(Version current)
        => All.Where(v => v.Version <= current).OrderByDescending(v => v.Version).FirstOrDefault();
}
