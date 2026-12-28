using System.Text;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Pipeline;

namespace GVT.Core.Aliyun;

// 队友话还没说完时的草稿翻译：固定用快档模型、一次请求、不重翻。说完后会用正式译文整句覆盖。
public sealed partial class QwenTranslator
{
    internal string DraftPrompt(string partial, Direction direction, IReadOnlyList<string> recentContext, string earlier)
    {
        var source = Lang.Get(direction.From).EnglishName;
        var target = direction.To == Lang.Zh ? "Simplified Chinese" : Lang.Get(direction.To).EnglishName;
        var sb = new StringBuilder()
            .AppendLine($"You write live subtitles of a teammate's voice chat in {_glossary.GameEn} while they are still speaking.")
            .AppendLine($"Translate the {source} speech into {target}, in the short, casual wording gamers use.")
            .AppendLine("The sentence is unfinished: translate only the words that are there. Never guess or complete what comes next, and do not add an ellipsis.")
            .AppendLine("Keep negations, directions, numbers and who-did-what exactly. Leave player names and nicknames in English letters.")
            .AppendLine("If some words make no sense, translate them literally; never add advice, commands or remarks that were not said. Never answer the message.")
            .AppendLine("Reply with the translation only, no quotes.");
        var relevant = RelevantTerms(_glossary, direction, partial);
        if (relevant.Count > 0) sb.AppendLine("Glossary: " + string.Join("; ", relevant.Select(t => $"{t.Source} => {t.Target}")));
        if (recentContext.Count > 0) sb.AppendLine("Earlier messages (context only): " + string.Join(" | ", recentContext.TakeLast(2)));
        if (earlier.Length > 0) sb.AppendLine("Already on screen for the earlier part of this same sentence (do not repeat it, continue after it): " + earlier);
        return sb.ToString();
    }

    public async Task<TranslationResult> DraftAsync(string partial, Direction direction, IReadOnlyList<string> recentContext, string earlier, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_cfg.RequestTimeoutMs);
        var body = new
        {
            model = TranslationStyles.Fast,
            temperature = 0.0,
            enable_thinking = false,
            max_tokens = 200,
            messages = new object[]
            {
                new { role = "system", content = DraftPrompt(partial, direction, recentContext, earlier) },
                new { role = "user", content = partial },
            },
        };
        try
        {
            var (content, inTok, outTok) = await CompleteAsync(TranslationStyles.Fast, body, timeout.Token).ConfigureAwait(false);
            return new TranslationResult(Clean(content), inTok, outTok);
        }
        catch (DashScopeException ex) when (ex.Message.Contains("data_inspection_failed"))
        {
            return new TranslationResult("", 0, 0, TranslationConfidence.Blocked);
        }
    }
}
