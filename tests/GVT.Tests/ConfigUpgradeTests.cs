using GVT.Core.Config;

namespace GVT.Tests;

/// <summary>老版本的设置升级到 1.0.6：翻译换到“自然”档，机器翻译不再提供。</summary>
public class ConfigUpgradeTests
{
    private static AppConfig LoadFrom(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvt-cfg-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try { return AppConfig.LoadOrCreate(path); }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("Llm", "qwen-flash")]
    [InlineData("Llm", "qwen3.8-flash")]
    [InlineData("Mt", "qwen-flash")]
    public void OldConfig_MovesToNaturalStyle(string translator, string model)
    {
        var cfg = LoadFrom($$"""{ "DashScope": { "Translator": "{{translator}}", "LlmModel": "{{model}}" }, "Budget": { "MtYuanPerMInputTokens": 0.7, "MtYuanPerMOutputTokens": 1.95 } }""");
        Assert.Equal(TranslatorKind.Llm, cfg.DashScope.Translator);
        Assert.Equal(TranslationStyles.Natural, cfg.DashScope.LlmModel);
        Assert.Equal((0.0, 0.0), (cfg.Budget.MtYuanPerMInputTokens, cfg.Budget.MtYuanPerMOutputTokens)); // 旧默认价清掉，改成按模型查表
        Assert.Equal(AppConfig.CurrentSettingsRevision, cfg.SettingsRevision);
    }

    [Fact]
    public void UpgradedConfig_KeepsLaterChoice()
    {
        // 升级过以后用户自己选了“快”：再启动不会又被改回去
        var cfg = LoadFrom($$"""{ "SettingsRevision": {{AppConfig.CurrentSettingsRevision}}, "DashScope": { "LlmModel": "qwen-flash" }, "Budget": { "MtYuanPerMInputTokens": 0.5 } }""");
        Assert.Equal(TranslationStyles.Fast, cfg.DashScope.LlmModel);
        Assert.Equal(0.5, cfg.Budget.MtYuanPerMInputTokens);
    }

    [Fact]
    public void OldPrices_BecomeAutomatic_ButOwnPricesStay()
    {
        var b = LoadFrom("""{ "SettingsRevision": 1, "Budget": { "SessionBudgetYuan": 8, "AsrYuanPerSecond": 0.00033, "TtsYuanPer10kChars": 0.9, "MtYuanPerMInputTokens": 0.8, "MtYuanPerMOutputTokens": 2.7, "AsrYuanPerMInputTokens": 6, "AsrYuanPerMOutputTokens": 4.5 } }""").Budget;
        Assert.Equal((0.0, 0.0, 0.0, 0.0, 0.0), (b.AsrYuanPerSecond, b.MtYuanPerMInputTokens, b.MtYuanPerMOutputTokens, b.AsrYuanPerMInputTokens, b.AsrYuanPerMOutputTokens));
        Assert.Equal((8.0, 0.9), (b.SessionBudgetYuan, b.TtsYuanPer10kChars));
    }

    [Fact]
    public void NewConfig_DefaultsToNatural_AndIsAlreadyCurrent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvt-cfg-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = AppConfig.LoadOrCreate(path);
            Assert.Equal(TranslationStyles.Natural, cfg.DashScope.LlmModel);
            Assert.Equal(AppConfig.CurrentSettingsRevision, cfg.SettingsRevision);
            Assert.True(cfg.Send.DoubleTapCancel);
            Assert.Equal(500, cfg.Send.HoldBeforeSendMs);
            Assert.Equal("qwen-audio-3.1-asr-flash-message", cfg.Send.PreviewAsrModel);
        }
        finally { File.Delete(path); }
    }
}
