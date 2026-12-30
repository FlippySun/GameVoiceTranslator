using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GVT.Core.Localization;

namespace GVT.Tests;

[CollectionDefinition("界面语言", DisableParallelization = true)]
public class LocCollection { }

/// <summary>界面多语言：所有界面文字都有英文翻译，占位符一致，XAML 和网页里没有漏掉没走翻译的中文。
/// 切换语言是全局状态，单独跑，免得别的测试在检查中文输出时被切成英文。</summary>
[Collection("界面语言")]
public class LocalizationTests
{
    private static readonly Regex Cjk = new(@"[\u4e00-\u9fff]");
    private static string Src => Path.Combine(AudioTests.FindRepoRoot(), "src");

    private static IEnumerable<string> SourceFiles(string pattern)
        => Directory.EnumerateFiles(Src, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>网页界面的源码，去掉注释。</summary>
    private static IEnumerable<(string Name, string Code)> WebFiles()
        => Directory.EnumerateFiles(Path.Combine(Src, "GVT.Web", "src"), "*.ts*", SearchOption.AllDirectories)
            .Select(f => (Path.GetFileName(f), Regex.Replace(Regex.Replace(File.ReadAllText(f), @"/\*.*?\*/", "", RegexOptions.Singleline),
                @"(?m)(^|[\s;{}(),])//.*$", "$1")));

    private static readonly Regex WebLiteral = new("\"((?:\\\\.|[^\"\\\\\\n])*)\"");

    /// <summary>源码里用到的全部界面文字键：XAML 的 {l:T '...'}、C# 的 T("...")，以及网页源码里带中文的字符串。</summary>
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
        // 网页里的中文字符串都是翻译键（页面标题、按钮表里的也是）
        foreach (var (_, code) in WebFiles())
            foreach (Match m in WebLiteral.Matches(code))
                if (Cjk.IsMatch(m.Groups[1].Value)) keys.Add(Regex.Unescape(m.Groups[1].Value));
        return keys;
    }

    private static readonly Regex Placeholder = new(@"\{\d+\}");

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("ru")]
    public void EveryUiStringIsTranslated(string language)
    {
        // 直接读这一种语言自己的表：LoadTable 会用英文垫底，缺了也看不出来
        var table = OwnTable(language);
        var missing = UsedKeys().Where(k => Cjk.IsMatch(k) && (!table.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v))).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, $"{language} 缺翻译 {missing.Count} 条：\n" + string.Join("\n", missing.Take(40)));
        var extra = table.Keys.Except(OwnTable("en").Keys).ToList();
        Assert.True(extra.Count == 0, $"{language} 比英文多出：\n" + string.Join("\n", extra.Take(40)));
        var absent = OwnTable("en").Keys.Except(table.Keys).ToList();
        Assert.True(absent.Count == 0, $"{language} 比英文少了：\n" + string.Join("\n", absent.Take(40)));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("ru")]
    public void Tables_PlaceholdersMatch(string language)
    {
        foreach (var (zh, text) in OwnTable(language))
        {
            var a = Placeholder.Matches(zh).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            var b = Placeholder.Matches(text).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            Assert.True(a.SequenceEqual(b), $"{language} 占位符不一致：{zh} → {text}");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    [InlineData("ru")]
    public void Tables_NoChineseLeft(string language)
    {
        // 语言选择里的“中文”之类允许保留汉字
        foreach (var (zh, text) in OwnTable(language))
            if (zh != "中文") Assert.False(Cjk.IsMatch(text), $"{language} 里还有汉字：{zh} → {text}");
    }

    private static Dictionary<string, string> OwnTable(string language)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Src, "GVT.Core", "Localization", language + ".json")))!;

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
    public void Web_HasNoRawChineseText()
    {
        // 字符串之外还有中文 = 直接写在页面上、没走 t()
        var bad = WebFiles().SelectMany(f => WebLiteral.Replace(f.Code, "\"\"").Split('\n').Where(line => Cjk.IsMatch(line)).Select(line => $"{f.Name}: {line.Trim()}")).ToList();
        Assert.True(bad.Count == 0, "没有走翻译的中文：\n" + string.Join("\n", bad));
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
