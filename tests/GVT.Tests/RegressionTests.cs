using GVT.Core.Quality;
using Xunit;

namespace GVT.Tests;

public class RegressionTests
{
    [Fact]
    public void Parse_UsesCommentsAsSections_SkipsFileHeader()
    {
        var lines = new[]
        {
            "# 中文 → 英文 关键语义测试。格式：……",
            "# 否定",
            "别开枪\tdon't/do not/hold",
            "",
            "# 改口",
            "左边……不对，右边\tright|!left\t\t方位,改口",
            "只有参考\t\t参考译文",
        };
        var cases = Regression.Parse(lines, "zh2en", "cod");
        Assert.Equal(3, cases.Count);
        Assert.Equal("否定", cases[0].Section);
        Assert.Equal(new[] { "don't/do not/hold" }, cases[0].Must);
        Assert.Equal("改口", cases[1].Section);
        Assert.Equal(new[] { "right", "!left" }, cases[1].Must);
        Assert.Equal(new[] { "方位", "改口" }, cases[1].Tags);
        Assert.True(cases[2].Manual);
        Assert.Equal("参考译文", cases[2].Reference);
    }

    [Fact]
    public void Id_DependsOnDirectionPackAndSource_NotOnOrder()
    {
        var a = Regression.Parse(new[] { "x\ty", "z\tw" }, "zh2en", "cod");
        var b = Regression.Parse(new[] { "z\tw", "x\ty" }, "zh2en", "cod");
        Assert.Equal(a[0].Id, b[1].Id);
        Assert.NotEqual(a[0].Id, Regression.Parse(new[] { "x\ty" }, "zh2en", "cs2")[0].Id);
        Assert.NotEqual(a[0].Id, Regression.Parse(new[] { "x\ty" }, "en2zh", "cod")[0].Id);
    }

    [Theory]
    [InlineData("Don't shoot", "don't/do not", true)]
    [InlineData("Hold fire", "don't/do not", false)]
    [InlineData("Go to the right building", "!left", true)]
    [InlineData("Left, no right", "!left", false)]
    [InlineData("I'll take a look", "!A", true)]      // 单个字母区分大小写，不误伤 a
    [InlineData("Go to A", "!A", false)]
    [InlineData("右边那栋楼", "!左", true)]
    [InlineData("左边那栋楼", "!左", false)]
    [InlineData("Covering B", "B|cover", true)]
    public void Missing_FollowsKeywordRules(string translation, string must, bool ok)
        => Assert.Equal(ok, Regression.Missing(translation, must.Split('|')).Length == 0);

    private static CaseResult Case(string id, params bool[] passes) => new()
    {
        Id = id,
        Source = id,
        Direction = "zh2en",
        Translations = passes.Select(_ => "t").ToList(),
        Missing = passes.Select(p => p ? Array.Empty<string>() : new[] { "x" }).ToList(),
        Ms = passes.Select(_ => 500.0).ToList(),
    };

    private static RegressionReport Report(string env, double p50, params CaseResult[] cases)
    {
        var r = new RegressionReport { Env = env, Cases = cases.ToList() };
        r.Summary = Regression.Summarize(r.Cases);
        r.Summary.P50Ms = p50;
        return r;
    }

    [Fact]
    public void Compare_ReportsBrokenAndFixed()
    {
        var before = Report("local", 500, Case("a", true, true), Case("b", false, false), Case("c", true, true));
        var now = Report("local", 500, Case("a", false, false), Case("b", true, true), Case("c", true, true));
        var diff = Regression.Compare(before, now);
        Assert.Single(diff.Broken);
        Assert.Equal("a", diff.Broken[0].Now.Id);
        Assert.Single(diff.Fixed);
        Assert.True(diff.Regressed); // 改好一句不能抵消改坏一句
    }

    [Fact]
    public void Compare_UnstableCase_IsReportedButNotARegressionByItself()
    {
        var before = Report("local", 500, Enumerable.Range(0, 60).Select(i => Case("k" + i, true, true)).ToArray());
        var cases = Enumerable.Range(0, 60).Select(i => Case("k" + i, true, true)).ToArray();
        cases[0] = Case("k0", true, false);
        var now = Report("local", 500, cases);
        var diff = Regression.Compare(before, now);
        Assert.Single(diff.Unstable);
        Assert.Empty(diff.Broken);
        Assert.False(diff.Regressed); // 120 次里错 1 次 < 2 个百分点
    }

    [Fact]
    public void Compare_FailRateIncrease_IsARegression()
    {
        var before = Report("local", 500, Enumerable.Range(0, 10).Select(i => Case("k" + i, true, true)).ToArray());
        var cases = Enumerable.Range(0, 10).Select(i => Case("k" + i, true, true)).ToArray();
        cases[0] = Case("k0", true, false);
        var diff = Regression.Compare(before, Report("local", 500, cases));
        Assert.True(diff.Regressed); // 20 次里错 1 次 = 5%
    }

    [Fact]
    public void Compare_NewCasesDoNotCountTowardsFailRate()
    {
        var before = Report("local", 500, Case("a", true, true));
        var now = Report("local", 500, Case("a", true, true), Case("new", false, false));
        var diff = Regression.Compare(before, now);
        Assert.Single(diff.Added);
        Assert.False(diff.Regressed);
    }

    [Fact]
    public void Compare_LatencyOnlyComparedInSameEnvironment()
    {
        var before = Report("local", 500, Case("a", true, true));
        Assert.True(Regression.Compare(before, Report("local", 700, Case("a", true, true))).Regressed);
        Assert.False(Regression.Compare(before, Report("local", 550, Case("a", true, true))).Regressed);
        var ci = Regression.Compare(before, Report("ci", 2000, Case("a", true, true)));
        Assert.Null(ci.P50Ratio);
        Assert.False(ci.Regressed);
    }

    [Fact]
    public void Report_RoundTripsThroughJson()
    {
        var r = Report("ci", 432, Case("a", true, false));
        r.Fingerprint = "abc12345";
        var back = RegressionReport.FromJson(r.ToJson());
        Assert.Equal("abc12345", back.Fingerprint);
        Assert.True(back.Cases[0].Unstable);
        Assert.Equal(432, back.Summary.P50Ms);
    }

    [Fact]
    public void RepoCorpus_ParsesAndEveryPackExists()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var cases = Regression.LoadDirectory(Path.Combine(root!, "corpus"), GVT.Core.Config.TermStore.DefaultPackId);
        Assert.True(cases.Count >= 80);
        var packs = GVT.Core.Config.TermStore.LoadBuiltInPacks().Select(p => p.Id).ToHashSet();
        Assert.All(cases.Select(c => c.Pack).Distinct(), p => Assert.Contains(p, packs));
        // 同一方向、同一术语包里不能有重复的句子（编号会撞）
        Assert.Equal(cases.Count, cases.Select(c => c.Id).Distinct().Count());
    }
}
