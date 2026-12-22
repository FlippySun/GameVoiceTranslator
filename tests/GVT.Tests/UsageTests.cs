using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Tests;

/// <summary>花费：按模型单价算、按天累计、存盘。</summary>
public class UsageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gvt-usage-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "usage.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static double Cost(Charge c, BudgetConfig? b = null) => Pricing.Cost(c, b ?? new BudgetConfig());

    [Theory]
    [InlineData("qwen-flash", 0.15 + 1.5)]
    [InlineData("qwen3.7-flash", 0.2 + 0.8)]
    [InlineData("qwen3.8-flash", 0.8 + 2.7)]
    public void Translate_UsesPriceOfChosenStyle(string model, double yuan)
        => Assert.Equal(yuan, Cost(new Charge(ServiceKind.Translate, model, InputTokens: 1_000_000, OutputTokens: 1_000_000)), 9);

    [Theory]
    [InlineData("fun-asr-realtime", 0.33)]
    [InlineData("qwen3-asr-flash-realtime", 0.33)] // 不能匹配到更短的 qwen3-asr-flash
    [InlineData("qwen3-asr-flash", 0.22)]
    [InlineData("fun-asr-realtime-2026-02-28", 0.33)]
    public void Asr_BySeconds(string model, double yuan)
        => Assert.Equal(yuan, Cost(new Charge(ServiceKind.Asr, model, Seconds: 1000)), 9);

    [Fact]
    public void Speech_ByTokensOrByChars()
    {
        // 平台两种数字都会返回：按 token 收费的模型不看字符数，按字符收费的不看 token
        Assert.Equal(1.5 + 12, Cost(new Charge(ServiceKind.Speech, "qwen-audio-3.1-tts-flash", InputTokens: 1_000_000, OutputTokens: 1_000_000, Chars: 500_000)), 9);
        Assert.Equal(1.4, Cost(new Charge(ServiceKind.Speech, "qwen-audio-3.1-tts-plus", InputTokens: 5000, OutputTokens: 90000, Chars: 10_000)), 9);
        Assert.Equal(6 + 4.5, Cost(new Charge(ServiceKind.Asr, "qwen-audio-3.1-asr-flash-message", InputTokens: 1_000_000, OutputTokens: 1_000_000)), 9);
    }

    [Fact]
    public void EveryModelTheAppOffers_HasAPrice()
    {
        var cfg = new AppConfig();
        var models = new[] { cfg.Send.AsrModel, cfg.Receive.AsrModel, cfg.Send.PreviewAsrModel, cfg.DashScope.AsrModel, cfg.DashScope.TtsModel, cfg.DashScope.MtModel, TranslationStyles.Fast, TranslationStyles.Balanced, TranslationStyles.Natural, VoiceCatalog.QwenAudio, VoiceCatalog.QwenAudioPlus, VoiceCatalog.CosyV3 }
            .Concat(VoiceCatalog.English.Concat(VoiceCatalog.Chinese).Select(v => v.Model)).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct();
        Assert.All(models, m => Assert.True(Pricing.Find(m!) != null, m));
    }

    [Fact]
    public void CustomPrice_Overrides_AndUnknownModelIsNotFree()
    {
        var b = new BudgetConfig { MtYuanPerMInputTokens = 0.4, TtsYuanPer10kChars = 0.5 };
        Assert.Equal(0.4 + 2.7, Cost(new Charge(ServiceKind.Translate, "qwen3.8-flash", InputTokens: 1_000_000, OutputTokens: 1_000_000), b), 9);
        Assert.Equal(0.5, Cost(new Charge(ServiceKind.Speech, "qwen-audio-3.1-tts-flash", InputTokens: 9999, OutputTokens: 9999, Chars: 10_000), b), 9);
        foreach (var k in Enum.GetValues<ServiceKind>())
            Assert.True(Cost(new Charge(k, "someday-model", 10, 1000, 1000, 1000)) > 0);
    }

    [Fact]
    public void Ledger_SumsByDayAndMonth_AndSurvivesRestart()
    {
        var now = new DateTime(2026, 12, 31, 23, 50, 0);
        var budget = new BudgetConfig();
        using (var l = new UsageLedger(File_, budget, () => now))
        {
            l.Add(new Charge(ServiceKind.Speech, "cosyvoice-v3-flash", Chars: 10_000)); // ¥1
            now = new DateTime(2026, 12, 30);
            l.Add(new Charge(ServiceKind.Translate, "qwen3.8-flash", InputTokens: 1_000_000)); // ¥0.8
            now = new DateTime(2026, 12, 31, 23, 59, 0);
            Assert.Equal(1.0, l.Today.Total, 6);
            Assert.Equal(1.8, l.ThisMonth.Total, 6);
            Assert.Equal(0.8, l.ThisMonth.Translate, 6);
            now = new DateTime(2027, 1, 1); // 过了零点、换了月
            Assert.Equal(0, l.Today.Total);
            Assert.Equal(0, l.ThisMonth.Total);
            l.Add(new Charge(ServiceKind.Asr, "fun-asr-realtime", Seconds: 1000));
        }
        using var again = new UsageLedger(File_, budget, () => now);
        Assert.Equal(0.33, again.Today.Asr, 6);
        now = new DateTime(2026, 12, 31);
        Assert.Equal(1.8, again.ThisMonth.Total, 6);
    }

    [Fact]
    public void Ledger_DamagedFile_StartsOver()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "{ \"Days\": { \"2026-12-22\": { \"Asr\": 1 }, \"乱写\": { \"Asr\": 5 }, \"2026-12-21\": null } }");
        using (var l = new UsageLedger(File_, new BudgetConfig(), () => new DateTime(2026, 12, 22))) Assert.Equal(1, l.ThisMonth.Total);
        File.Delete(File_ + ".bak");
        File.WriteAllText(File_, "\0\0\0\0");
        using (var l = new UsageLedger(File_, new BudgetConfig())) Assert.Equal(0, l.ThisMonth.Total);
    }

    [Fact]
    public void Meter_OverBudget()
    {
        var m = new UsageMeter(new BudgetConfig { SessionBudgetYuan = 1 });
        m.Add(new Charge(ServiceKind.Speech, "cosyvoice-v3-flash", Chars: 9_000));
        Assert.False(m.OverBudget);
        m.Add(new Charge(ServiceKind.Speech, "cosyvoice-v3-flash", Chars: 1_000));
        Assert.True(m.OverBudget);
        m.ExtraBudgetYuan = 5;
        Assert.False(m.OverBudget);
    }
}
