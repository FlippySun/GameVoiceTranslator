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
