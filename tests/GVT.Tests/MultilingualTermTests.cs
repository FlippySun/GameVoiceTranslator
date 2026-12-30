using GVT.Core.Config;
using GVT.Core.Language;

namespace GVT.Tests;

/// <summary>术语和玩家名字的日语、韩语。</summary>
public class MultilingualTermTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-multi-" + Guid.NewGuid().ToString("N"));

    public MultilingualTermTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static GlossaryEntry Grenade() => new()
    {
        Zh = "手雷", En = "grenade",
        Names = new() { ["ja"] = "グレネード", ["ko"] = "수류탄" },
        Aliases = new() { ["ja"] = ["グレ"] },
    };

    [Fact]
    public void TargetAndForms_UseEachLanguagesName()
    {
        var e = Grenade();
        Assert.Equal("グレネード", e.TargetIn(Lang.Ja));
        Assert.Equal("수류탄", e.TargetIn(Lang.Ko));
        Assert.Equal(["グレネード", "グレ"], e.FormsIn(Lang.Ja));
        // 没有叫法的语言：不给模型这条
        Assert.Equal("", new GlossaryEntry { Zh = "手雷", En = "grenade" }.TargetIn(Lang.Ja));
    }

    [Fact]
    public void KeepOriginal_FallsBackToEnglishInJapaneseAndKorean()
    {
        var gun = new GlossaryEntry { Zh = "Patriot XMR", En = "Patriot XMR", KeepOriginal = true };
        Assert.Equal("Patriot XMR", gun.TargetIn(Lang.Ja));
        Assert.Contains("Patriot XMR", gun.FormsIn(Lang.Ko));
        // 有自己叫法的用自己的
        gun.SetNames(Lang.Ko, "패트리어트", []);
        Assert.Equal("패트리어트", gun.TargetIn(Lang.Ko));
    }

    [Fact]
    public void SetNames_AddsAndRemovesALanguage()
    {
        var e = Grenade();
        var copy = e.Clone();
        e.SetNames(Lang.Ja, "  ", []);
        e.SetNames(Lang.Ko, "", []);
        Assert.Null(e.Names);
        Assert.Null(e.Aliases);
        // 改副本不影响原来那条
        Assert.Equal("グレネード", copy.NameIn(Lang.Ja));
    }

    [Fact]
    public void Terms_WorkInEveryDirection()
    {
        var g = new Glossary { Entries = { Grenade(), new GlossaryEntry { En = "flank", Names = new() { ["ja"] = "裏取り" } } } };
        Assert.Contains(("グレネード", "手雷"), g.TermsFor(new Direction(Lang.Ja, Lang.Zh)));
        Assert.Contains(("グレ", "grenade"), g.TermsFor(new Direction(Lang.Ja, Lang.En)));
        Assert.Contains(("手雷", "グレネード"), g.TermsFor(new Direction(Lang.Zh, Lang.Ja)));
        Assert.Contains(("grenade", "수류탄"), g.TermsFor(new Direction(Lang.En, Lang.Ko)));
        // 没写中文的词条：日译英能用，有中文的方向不用
        Assert.Contains(("裏取り", "flank"), g.TermsFor(new Direction(Lang.Ja, Lang.En)));
        Assert.DoesNotContain(g.TermsFor(new Direction(Lang.Ja, Lang.Zh)), t => t.Source == "裏取り");
    }

    [Fact]
    public void PlayerNames_KeepEachLanguagesSpelling()
    {
        var ja = PlayerNames.Create("Rain", ["レイン", "あめ"], [], me: false, language: Lang.Ja);
        Assert.Equal("レイン", ja.NameIn(Lang.Ja));
        Assert.Equal(["あめ"], ja.AliasesIn(Lang.Ja));
        Assert.Equal("Rain", ja.Zh);

        // 换成说中文再改一次：日语叫法还在
        var zh = PlayerNames.Create("Rain", ["阿雨"], [], me: false, language: Lang.Zh, previous: ja);
        Assert.Equal("阿雨", zh.Zh);
        Assert.Equal("レイン", zh.NameIn(Lang.Ja));
    }

    [Fact]
    public void MyTerm_OverridingBuiltIn_KeepsItsJapaneseAndKoreanNames()
    {
        var store = new TermStore(_dir);
        var builtIn = store.Build("cod", "").Entries.First(e => e.NameIn(Lang.Ja).Length > 0 && e.NameIn(Lang.Ko).Length > 0);
        // 旧版里改过的内置词条只有中英文
        store.UpsertMy(new GlossaryEntry { Zh = "改过的说法", En = builtIn.En });

        var merged = store.Build("cod", "").Entries.Single(e => e.En == builtIn.En);
        Assert.Equal("改过的说法", merged.Zh);
        Assert.Equal(builtIn.NameIn(Lang.Ja), merged.NameIn(Lang.Ja));
        Assert.Equal(builtIn.NameIn(Lang.Ko), merged.NameIn(Lang.Ko));

        // 自己写了某种语言的，用自己的
        var mine = new GlossaryEntry { Zh = "改过的说法", En = builtIn.En };
        mine.SetNames(Lang.Ja, "じぶん", []);
        store.UpsertMy(mine);
        merged = store.Build("cod", "").Entries.Single(e => e.En == builtIn.En);
        Assert.Equal("じぶん", merged.NameIn(Lang.Ja));
        Assert.Empty(merged.AliasesIn(Lang.Ja));
        Assert.Equal(builtIn.NameIn(Lang.Ko), merged.NameIn(Lang.Ko));
    }

    [Fact]
    public void JapaneseToKoreanTerm_WithoutEnglish_DoesNotLeakIntoEnglish()
    {
        var store = new TermStore(_dir);
        var mine = new GlossaryEntry();
        mine.SetNames(Lang.Ja, "うらどり", []);
        mine.SetNames(Lang.Ko, "뒤치기", []);
        store.UpsertMy(mine);
        store.UpsertMy(mine.Clone()); // 再存一次还是一条
        Assert.Single(store.My.Entries);

        var g = store.Build("fps", "");
        Assert.Contains(("うらどり", "뒤치기"), g.TermsFor(new Direction(Lang.Ja, Lang.Ko)));
        Assert.DoesNotContain(g.TermsFor(new Direction(Lang.Ja, Lang.En)), t => t.Source == "うらどり");
        Assert.DoesNotContain(g.TermsFor(Direction.EnToZh).Concat(g.TermsFor(Direction.ZhToEn)), t => t.Source.Length == 0 || t.Target.Length == 0);
        Assert.Equal("うらどり", mine.Label);

        // 只改过中文、日语叫法的词不会让英译中的“凭空多出的词”检查误报
        var zhOnly = new Glossary { Entries = { new GlossaryEntry { Zh = "撤离直升机", Names = new() { ["ja"] = "回収ヘリ" } } } };
        Assert.Null(zhOnly.InventedTerm("go to the bird", "去撤离直升机"));
    }

    [Fact]
    public void Nicknames_InShortNameColumn_CountForJapaneseAndKoreanSpeakers()
    {
        var mate = PlayerNames.Create("Raikou99", [], ["らいこう"], me: false);
        Assert.Contains("らいこう", mate.FormsIn(Lang.Ja));
        var g = new Glossary { Entries = { mate } };
        Assert.Contains(("らいこう", "Raikou99"), g.TermsFor(new Direction(Lang.Ja, Lang.Zh)));
    }

    [Theory]
    [InlineData(Lang.Zh, Lang.En, Lang.Zh)]
    [InlineData(Lang.Zh, Lang.Ja, Lang.Zh)]
    [InlineData(Lang.En, Lang.Zh, Lang.Zh)]
    [InlineData(Lang.En, Lang.Ja, Lang.Ja)]
    [InlineData(Lang.En, Lang.Ko, Lang.Ko)]
    [InlineData(Lang.En, Lang.En, Lang.Zh)]
    [InlineData(Lang.Ja, Lang.En, Lang.Ja)]
    public void NicknameColumn_FollowsTheLanguageNamesAreSaidIn(string speak, string mate, string column)
        => Assert.Equal(column, PlayerNames.NameLanguage(speak, mate));

    [Fact]
    public void KoreanTranslation_MayBeOnlyAModelName()
    {
        var zhToKo = new Direction(Lang.Zh, Lang.Ko);
        Assert.Null(GVT.Core.Aliyun.QwenTranslator.Problem("AWP！", "AWP!", zhToKo));
        Assert.Null(GVT.Core.Aliyun.QwenTranslator.Problem("M4。", "M4", zhToKo));
        // 原话里的中文词不能原样留在韩语里；要保留原名的队友名字除外
        Assert.NotNull(GVT.Core.Aliyun.QwenTranslator.Problem("兄弟，我是寻宝鼠。", "형, 나 寻宝鼠이야.", zhToKo));
        Assert.Null(GVT.Core.Aliyun.QwenTranslator.Problem("小明，快跑", "小明, 빨리 뛰어", zhToKo, new HashSet<string> { "小明" }));
        Assert.Null(GVT.Core.Aliyun.QwenTranslator.Problem("维克托", "Vector", zhToKo, new HashSet<string> { "Vector" }));
        // 整句没翻还是要重翻
        Assert.NotNull(GVT.Core.Aliyun.QwenTranslator.Problem("快跑", "Run now", zhToKo));
    }

    [Fact]
    public void Review_FindsTwoSyllableKoreanWords()
    {
        var words = GVT.Core.Feedback.SessionReview.RecurringWords(
            [("저 걱 있어", "저 저격 있어"), ("저 걱 조심해", "저 저격 조심해")], _ => false);
        Assert.Contains(words, w => w.Word == "저격");
    }

    public static TheoryData<string> BuiltInPacks()
    {
        var data = new TheoryData<string>();
        foreach (var p in TermStore.LoadBuiltInPacks()) data.Add(p.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(BuiltInPacks))]
    public void Packs_NoJapaneseOrKoreanWordMeansTwoThings(string pack)
    {
        var g = new TermStore(_dir).Build(pack, "");
        foreach (var lang in new[] { Lang.Ja, Lang.Ko, Lang.Ru })
        {
            var conflicts = g.TermsFor(new Direction(lang, Lang.En))
                .GroupBy(t => t.Source, StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Select(t => t.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .Select(x => $"{x.Key} → {string.Join(" / ", x.Select(t => t.Target).Distinct())}").ToList();
            Assert.True(conflicts.Count == 0, $"{pack} {lang}: " + string.Join("; ", conflicts));
        }
    }

    [Theory]
    [MemberData(nameof(BuiltInPacks))]
    public void Packs_NamesAreWrittenInTheirOwnScript(string pack)
    {
        var entries = TermStore.LoadBuiltInPacks().Single(p => p.Id == pack).Entries;
        foreach (var e in entries)
        {
            // 韩语叫法里不会有汉字或假名
            Assert.All(e.FormsIn(Lang.Ko), f => Assert.False(LanguageText.HasHan(f) || LanguageText.HasKana(f), $"{e.En}: {f}"));
            Assert.All(e.FormsIn(Lang.Ja), f => Assert.False(LanguageText.HasHangul(f), $"{e.En}: {f}"));
            // 一个字的别名会误匹配到别的词上
            foreach (var lang in new[] { Lang.Ja, Lang.Ko, Lang.Ru })
                Assert.All(e.AliasesIn(lang), a => Assert.True(a.Trim().Length >= 2, $"{e.En}: {a}"));
        }
    }
}
