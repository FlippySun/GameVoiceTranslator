using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Config;

namespace GVT.Tests;

public class TermTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-terms-" + Guid.NewGuid().ToString("N"));

    public TermTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>仓库里的全部术语包：内置的 + community/packs 里的，内容规则一样。</summary>
    internal static List<TermPack> RepoPacks()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        return TermStore.LoadBuiltInPacks()
            .Concat(Directory.GetFiles(Path.Combine(root!, "community", "packs"), "*.json")
                .Where(f => Path.GetFileName(f) != "index.json")
                .Select(f => JsonSerializer.Deserialize<TermPack>(File.ReadAllText(f), AppConfig.JsonOptions)!))
            .ToList();
    }

    [Fact]
    public void RepoPacks_AreValid()
    {
        var packs = RepoPacks();
        Assert.Contains(packs, p => p.Id == "fps");
        Assert.Contains(packs, p => p.Id == "cod" && p.Extends == "fps");
        foreach (var p in packs)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.False(string.IsNullOrWhiteSpace(p.GameEn));
            Assert.All(p.Entries, e =>
            {
                Assert.False(string.IsNullOrWhiteSpace(e.En));
                Assert.True(e.KeepOriginal || !string.IsNullOrWhiteSpace(e.Zh), e.En);
            });
            // 同一个包里不该有重复的词（会互相覆盖）
            var dup = p.Entries.Where((e, i) => p.Entries.Take(i).Any(o => o.SameTerm(e))).Select(e => e.En).ToList();
            Assert.True(dup.Count == 0, $"{p.Id} 重复：{string.Join(", ", dup)}");
        }
    }

    [Fact]
    public void Cod_IncludesFpsBase_AndAllLegacyTerms()
    {
        var g = new TermStore(_dir).Build("cod", "");
        Assert.Equal("cod", g.PackId);
        Assert.Contains(g.Entries, e => e.En == "exfil");        // COD 自己的
        Assert.Contains(g.Entries, e => e.En == "cover me");     // 通用基础包的
        // 1.0.2 默认表里的词全部还在（拆成了两个包）
        foreach (var old in TermStore.LoadLegacyDefault())
            Assert.Contains(g.Entries, e => e.SameTerm(old));
    }

    [Fact]
    public void UnknownPack_FallsBackToDefault()
        => Assert.Equal(TermStore.DefaultPackId, new TermStore(_dir).Build("no-such-game", "").PackId);

    [Fact]
    public void MyTerms_OverrideAddAndDisable()
    {
        var s = new TermStore(_dir);
        s.Activate("cod", "");
        s.UpsertMy(new GlossaryEntry { Zh = "撤", En = "exfil", Category = "动作" });                  // 改写内置
        s.UpsertMy(new GlossaryEntry { Zh = "Cardinal", En = "Cardinal", KeepOriginal = true });      // 新增
        s.UpsertMy(new GlossaryEntry { Zh = "蹲点", En = "camping", Disabled = true, Pack = "cod" }); // 屏蔽

        var g = s.Current;
        Assert.Equal("撤", g.Entries.Single(e => e.En == "exfil").Zh);
        Assert.Contains(g.Entries, e => e.En == "Cardinal");
        Assert.DoesNotContain(g.Entries, e => e.En == "camping");

        // 重新读取（写到了 my-terms.json）
        var again = new TermStore(_dir).Build("cod", "");
        Assert.Equal("撤", again.Entries.Single(e => e.En == "exfil").Zh);
        // 只对 cod 屏蔽：通用包里还在
        Assert.Contains(new TermStore(_dir).Build("fps", "").Entries, e => e.En == "camping");
    }

    [Fact]
    public void PackScopedTerm_OnlyInThatPack()
    {
        var s = new TermStore(_dir);
        s.Activate("cod", "");
        s.UpsertMy(new GlossaryEntry { Zh = "深层金库", En = "deep vault", Pack = "cod" });
        Assert.Contains(s.Build("cod", "").Entries, e => e.En == "deep vault");
        Assert.DoesNotContain(s.Build("fps", "").Entries, e => e.En == "deep vault");
    }

    [Fact]
    public void CurrentIsUpdatedInPlace()
    {
        var s = new TermStore(_dir);
        var g = s.Activate("cod", "");
        var tr = new QwenTranslator(new DashScopeConfig(), "k", g);
        Assert.DoesNotContain("Cardinal", tr.BuildLlmMessages("I have an incredible cardinal.", Direction.EnToZh, []).System);
        s.UpsertMy(new GlossaryEntry { Zh = "Cardinal", En = "Cardinal", KeepOriginal = true, Category = "武器" });
        var sys = tr.BuildLlmMessages("I have an incredible cardinal.", Direction.EnToZh, []).System;
        Assert.Contains("Cardinal => Cardinal (a name: keep it in English)", sys);
    }

    [Fact]
    public void KeepOriginal_AllowsEnglishInChineseTranslation()
    {
        var g = new Glossary { Entries = { new GlossaryEntry { Zh = "Patriot XMR", En = "Patriot XMR", KeepOriginal = true, Misheard = { "Patriot XML" } } } };
        var keep = g.KeepOriginalWords();
        // 原句是小写 patriot，译文写成 Patriot XMR：不算夹带英文
        Assert.Null(QwenTranslator.Problem("i swapped to the patriot xmr", "我换成 Patriot XMR 了", Direction.EnToZh, keep));
        Assert.NotNull(QwenTranslator.Problem("i swapped to the patriot xmr", "我换成 Patriot XMR 了", Direction.EnToZh));
        // 英文错写法映射到正确的名字
        Assert.Contains(("Patriot XML", "Patriot XMR"), QwenTranslator.RelevantTerms(g, Direction.EnToZh, "Right, Patriot XML."));
        // 保留原名的词不进中文热词，英文错写法也不进英文热词
        g.Entries[0].Hotword = true;
        Assert.Empty(g.HotwordsFor(Direction.ZhToEn));
        Assert.DoesNotContain("Patriot XML", g.HotwordsFor(Direction.EnToZh).Keys);
    }

    [Fact]
    public void ScenePrompts_UsePackGameAndTeammateNote()
    {
        var g = new TermStore(_dir).Build("fps", "Teammates are often Australian.");
        var en = g.AsrScenePromptFor(Direction.EnToZh);
        Assert.StartsWith("Team voice chat in a multiplayer shooter game. Teammates are often Australian.", en);
        Assert.DoesNotContain("Call of Duty", en);
        Assert.StartsWith("这是多人射击游戏的组队语音", g.AsrScenePromptFor(Direction.ZhToEn));

        var tr = new QwenTranslator(new DashScopeConfig(), "k", new TermStore(_dir).Build("cod", ""));
        Assert.Contains("Call of Duty", tr.BuildLlmMessages("hi", Direction.EnToZh, []).System);
        Assert.Contains("Call of Duty", tr.LanguageJudgePrompt);
        Assert.DoesNotContain("Australian", tr.LanguageJudgePrompt);
    }

    [Fact]
    public void Migrate_UnchangedLegacy_MovesNothing()
    {
        var legacy = Path.Combine(_dir, "glossary.json");
        File.WriteAllText(legacy, JsonSerializer.Serialize(new Glossary { Entries = TermStore.LoadLegacyDefault() }, AppConfig.JsonOptions));
        var s = new TermStore(_dir);
        Assert.Equal(0, s.MigrateLegacy(legacy));
        Assert.Empty(s.My.Entries);
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(legacy + ".bak"));
    }

    [Fact]
    public void Migrate_OnlyUserChanges()
    {
        var entries = TermStore.LoadLegacyDefault();
        entries.Single(e => e.En == "vault").EnAliases.Add("deep vault");          // 改了一条
        entries.RemoveAll(e => e.En == "camping");                                 // 删了一条
        entries.Add(new GlossaryEntry { Zh = "重装兵", En = "juggernaut" });       // 新增一条
        var legacy = Path.Combine(_dir, "glossary.json");
        File.WriteAllText(legacy, JsonSerializer.Serialize(new Glossary { Entries = entries }, AppConfig.JsonOptions));

        var s = new TermStore(_dir);
        Assert.Equal(3, s.MigrateLegacy(legacy));
        Assert.Contains(s.My.Entries, e => e.En == "vault" && e.EnAliases.Contains("deep vault"));
        Assert.Contains(s.My.Entries, e => e.En == "camping" && e.Disabled);
        Assert.Contains(s.My.Entries, e => e.En == "juggernaut");
        var g = s.Build("cod", "");
        Assert.DoesNotContain(g.Entries, e => e.En == "camping");
        Assert.Contains(g.Entries, e => e.En == "juggernaut");
    }

    [Fact]
    public void Migrate_NoLegacyFile_ReturnsMinusOne()
        => Assert.Equal(-1, new TermStore(_dir).MigrateLegacy(Path.Combine(_dir, "glossary.json")));

    [Fact]
    public void Import_RenamesWhenIdCollidesWithBuiltIn()
    {
        var file = Path.Combine(_dir, "mine.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new TermPack { Id = "cod", Name = "我的 COD", GameEn = "COD", Entries = { new GlossaryEntry { Zh = "测试", En = "test" } } }, AppConfig.JsonOptions));
        var s = new TermStore(_dir);
        var p = s.Import(file);
        Assert.Equal("cod-custom", p.Id);
        Assert.Equal("cod", new TermStore(_dir).Find("cod")!.Id);
        Assert.NotNull(new TermStore(_dir).Find("cod-custom"));
    }

    [Fact]
    public void ExportMerged_CanBeImportedBack()
    {
        var s = new TermStore(_dir);
        s.Activate("cod", "");
        s.UpsertMy(new GlossaryEntry { Zh = "重装兵", En = "juggernaut" });
        var file = Path.Combine(_dir, "export.json");
        s.ExportMerged(file);
        var p = new TermStore(Path.Combine(_dir, "other")).Import(file);
        Assert.Contains(p.Entries, e => e.En == "juggernaut");
        Assert.Contains(p.Entries, e => e.En == "cover me");
    }

    /// <summary>
    /// 1.0.6 之前自己加的术语“用来帮助识别”默认关，“铁卫”一直被识别成“铁位”。
    /// 升级时自己新加的中文术语一次性打开；改写内置术语、屏蔽的、中文就是英文名的不动；只做一次，之后用户关掉不会被再打开。
    /// </summary>
    [Fact]
    public void MyTerms_OldEntriesGetHotwordOnce()
    {
        var my = new MyTerms
        {
            Entries =
            {
                new GlossaryEntry { Zh = "铁卫", En = "Colossus", Pack = "cod" },       // 内置“巨像 → Colossus”换了个中文名
                new GlossaryEntry { Zh = "物资", En = "supplies" },                 // 改写内置词（fps 包的“物资”默认不当热词）
                new GlossaryEntry { Zh = "Rain", En = "Rain", KeepOriginal = true }, // 中文就是英文名
                new GlossaryEntry { Zh = "典狱长", En = "incarcerator", Disabled = true },
            },
        };
        File.WriteAllText(Path.Combine(_dir, "my-terms.json"), JsonSerializer.Serialize(my, AppConfig.JsonOptions));

        var s = new TermStore(_dir);
        Assert.True(s.My.Entries.Single(e => e.Zh == "铁卫").Hotword);
        Assert.False(s.My.Entries.Single(e => e.Zh == "物资").Hotword);
        Assert.False(s.My.Entries.Single(e => e.Zh == "Rain").Hotword);
        Assert.False(s.My.Entries.Single(e => e.Zh == "典狱长").Hotword);
        Assert.Contains("铁卫", s.Build("cod", "").HotwordsFor(Direction.ZhToEn).Keys);

        // 已经写回文件；之后用户手动关掉，重新打开软件也不会再被打开
        s.My.Entries.Single(e => e.Zh == "铁卫").Hotword = false;
        s.SaveMy();
        Assert.False(new TermStore(_dir).My.Entries.Single(e => e.Zh == "铁卫").Hotword);
    }
}

/// <summary>真实日志里译错的句子：内置 COD 包要能给出正确的术语（2026-11-27/28 的对局录音）。</summary>
public class CodPackFromLogsTests
{
    private static readonly Glossary G = TestTerms.Cod();

    [Theory]
    [InlineData("I have an incredible cardinal.", "可编码空白钥匙卡")]
    [InlineData("Right, patriot XML.", "Patriot XMR")]
    [InlineData("Hey Rand, you need sanctioned assassination papers?", "授权暗杀名单")]
    [InlineData("Oh, I got Viper since finally.", "Viper Sense")]
    [InlineData("Are we going into EXO?", "X01")]
    [InlineData("Lieutenant Charles Stashroomkay.", "Chol-Min 中尉的藏匿室钥匙")]
    [InlineData("You're the juggie.", "重甲兵")]
    public void LogSentences_GetTheRightTerm(string source, string expected)
        => Assert.Contains(GVT.Core.Aliyun.QwenTranslator.RelevantTerms(G, Direction.EnToZh, source), t => t.Target == expected);

    [Fact]
    public void NoEnglishFormMapsToTwoTranslations()
    {
        var forms = G.TermsFor(Direction.EnToZh).GroupBy(t => t.Source.ToLowerInvariant())
            .Where(g => g.Select(t => t.Target).Distinct().Count() > 1).Select(g => g.Key).ToList();
        Assert.True(forms.Count == 0, "冲突：" + string.Join(", ", forms));
    }

    [Fact]
    public void NoChineseFormMapsToTwoTranslations()
    {
        var forms = G.TermsFor(Direction.ZhToEn).GroupBy(t => t.Source)
            .Where(g => g.Select(t => t.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1).Select(g => g.Key).ToList();
        Assert.True(forms.Count == 0, "冲突：" + string.Join(", ", forms));
    }

    [Fact]
    public void Hotwords_DoNotIncludeMishearings()
    {
        var en = G.HotwordsFor(Direction.EnToZh).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in G.Entries)
            foreach (var m in e.Misheard) Assert.DoesNotContain(m, en);
    }

    [Fact]
    public void GunNames_StayInEnglish()
        => Assert.All(G.Entries.Where(e => e.Category == "武器" && e.En.Any(char.IsDigit)), e => Assert.True(e.KeepOriginal, e.En));
}

public class PackConsistencyTests
{
    [Fact]
    public void KeepOriginal_OnlyWhenNoChineseName()
        => Assert.All(TermTests.RepoPacks().SelectMany(p => p.Entries).Where(e => e.KeepOriginal),
            e => Assert.DoesNotContain(e.Zh, c => GVT.Core.Pipeline.TextUtil.IsCjk(c)));

    /// <summary>同一个包里两条词“算同一个词”（英文或中文相同）时，合并后后一条会把前一条顶掉。</summary>
    [Fact]
    public void NoTwoEntriesInAPackAreTheSameTerm()
    {
        foreach (var p in TermTests.RepoPacks())
            for (int i = 0; i < p.Entries.Count; i++)
                for (int j = i + 1; j < p.Entries.Count; j++)
                    Assert.False(p.Entries[i].SameTerm(p.Entries[j]), $"{p.Id}：“{p.Entries[i].En} / {p.Entries[i].Zh}”和“{p.Entries[j].En} / {p.Entries[j].Zh}”是同一个词");
    }

    [Fact]
    public void Callouts_AreShortAndNotEmptyKeys()
    {
        foreach (var p in TermTests.RepoPacks())
        {
            Assert.False(string.IsNullOrWhiteSpace(p.GameEn), p.Id);
            foreach (var (k, v) in p.Callouts)
            {
                var key = GVT.Core.Pipeline.QuickTranslations.Normalize(k);
                Assert.True(GVT.Core.Pipeline.QuickTranslations.IsShort(key), $"{p.Id}：报点“{k}”超过 {GVT.Core.Pipeline.QuickTranslations.MaxWords} 个词，永远查不到");
                Assert.True(v.Length == 0 || v.Any(GVT.Core.Pipeline.TextUtil.IsCjk) || v.Any(char.IsLetter), $"{p.Id}：报点“{k}”的中文是空的");
            }
        }
    }
}
