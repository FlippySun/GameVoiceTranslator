using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GVT.Core.Localization;

namespace GVT.Tests;

[CollectionDefinition("界面语言", DisableParallelization = true)]
public class LocCollection { }

/// <summary>界面多语言：所有界面文字都有英文翻译，占位符一致，XAML 里没有漏掉没包 {l:T} 的中文。
/// 切换语言是全局状态，单独跑，免得别的测试在检查中文输出时被切成英文。</summary>
[Collection("界面语言")]
public class LocalizationTests
{
    private static readonly Regex Cjk = new(@"[\u4e00-\u9fff]");
    private static string Src => Path.Combine(AudioTests.FindRepoRoot(), "src");

    private static IEnumerable<string> SourceFiles(string pattern)
        => Directory.EnumerateFiles(Src, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>源码里用到的全部界面文字键：XAML 的 {l:T '...'} 和 C# 的 T("...")。</summary>
    internal static HashSet<string> UsedKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var lt = new Regex(@"\{l:T '((?:[^'\\]|\\.)*)'\}");
        foreach (var f in SourceFiles("*.xaml"))
            foreach (var a in XDocument.Load(f).Descendants().SelectMany(e => e.Attributes()))
                foreach (Match m in lt.Matches(a.Value))
                    keys.Add(Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"));
        var ct = new Regex("(?<![A-Za-z0-9_])T\\(\"((?:[^\"\\\\]|\\\\.)*)\"");
        foreach (var f in SourceFiles("*.cs"))
            foreach (Match m in ct.Matches(File.ReadAllText(f)))
                keys.Add(Regex.Unescape(m.Groups[1].Value));
        return keys;
    }

    private static readonly Regex Placeholder = new(@"\{\d+\}");

    [Fact]
    public void EveryUiStringHasEnglish()
    {
        var en = Loc.LoadTable("en");
        var missing = UsedKeys().Where(k => Cjk.IsMatch(k) && (!en.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v))).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, $"缺英文翻译 {missing.Count} 条：\n" + string.Join("\n", missing.Take(40)));
    }

    [Fact]
    public void EnglishTable_PlaceholdersMatch_AndNoChineseLeft()
    {
        foreach (var (zh, en) in Loc.LoadTable("en"))
        {
            var a = Placeholder.Matches(zh).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            var b = Placeholder.Matches(en).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            Assert.True(a.SequenceEqual(b), $"占位符不一致：{zh} → {en}");
            // 语言选择里的“中文”、示例句之类允许保留中文
            if (zh != "中文") Assert.False(Cjk.IsMatch(en), $"英文里还有中文：{zh} → {en}");
        }
    }

    [Fact]
    public void Xaml_HasNoRawChineseText()
    {
        var attr = new Regex("\\b(Text|Content|ToolTip|Title|Value|Header)=\"([^\"]*)\"");
        var bad = new List<string>();
        foreach (var f in SourceFiles("*.xaml"))
            foreach (Match m in attr.Matches(File.ReadAllText(f)))
                if (!m.Groups[2].Value.StartsWith("{") && Cjk.IsMatch(m.Groups[2].Value) && m.Groups[2].Value is not ("中" or "中文界面"))
                    bad.Add($"{Path.GetFileName(f)}: {m.Value}");
        Assert.True(bad.Count == 0, "没有包 {l:T} 的中文：\n" + string.Join("\n", bad));
    }

    [Fact]
    public void SwitchingLanguage_TranslatesAndFallsBack()
    {
        var loc = Loc.Instance;
        var before = loc.Language;
        try
        {
            int changed = 0;
            loc.Changed += () => changed++;
            loc.SetLanguage("en");
            Assert.Equal("en", loc.Language);
            Assert.Equal(Loc.LoadTable("en")["准备就绪"], Loc.T("准备就绪"));
            Assert.Equal("没有翻译的句子", Loc.T("没有翻译的句子"));     // 找不到就显示中文
            Assert.Contains("3", Loc.T("发现 {0} 个问题，处理好后再点开始：", 3));
            loc.SetLanguage("zh");
            Assert.Equal("准备就绪", Loc.T("准备就绪"));
            loc.SetLanguage("xx");                                        // 不认识的语言退回中文
            Assert.Equal("zh", loc.Language);
            Assert.Equal(3, changed);
        }
        finally { loc.SetLanguage(before); }
    }
}
