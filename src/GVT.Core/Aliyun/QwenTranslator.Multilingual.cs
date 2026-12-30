using System.Text;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Pipeline;

namespace GVT.Core.Aliyun;

// 中译英、英译中以外的语种组合：通用提示词、译文检查和语种判断。
// 中英两个方向沿用 QwenTranslator.cs 里实测调过的提示词，一个字不改。
public sealed partial class QwenTranslator
{
    private static readonly Dictionary<string, string> Gamer = new()
    {
        [Lang.En] = "native English-speaking", [Lang.Zh] = "Chinese", [Lang.Ja] = "Japanese", [Lang.Ko] = "Korean", [Lang.Ru] = "Russian",
    };

    /// <summary>目标语言该是什么说话风格（含几个范例）。</summary>
    private static readonly Dictionary<string, string> Style = new()
    {
        [Lang.En] = "- Talk like a young American gamer on comms right now: contractions (I'm, don't, gonna, wanna, gotta), dropped subjects only where natives drop them, casual words (yeah, nah, my bad, no way, real quick, gimme). No textbook phrasing, no stiff full sentences. Register: \"One's downed behind the truck.\" \"Pick me up!\" \"Gonna loot first.\"",
        [Lang.Zh] = "- 说成国内年轻玩家开黑时的大白话：短句、用词像朋友之间说话，该省主语就省；原话有多冲就多冲，别自己加戏。不要书面语、不要翻译腔。范例语气：“车后面倒了一个”“快拉我！”“我先去舔一波”。",
        [Lang.Ja] = "- 日本の若いゲーマーがVCで話すようなタメ口にする：短く自然に、くだけた言い方で。敬語・書き言葉・翻訳調は使わない。ゲーム用語は日本のプレイヤーが実際に使う言い方（カタカナ語でよい）。口調の例：「トラックの後ろで一人ダウンしてる」「起こして！」「先に漁ってくる」。",
        [Lang.Ko] = "- 한국 젊은 게이머가 음성 채팅에서 쓰는 반말로: 짧고 자연스럽게. 존댓말, 문어체, 번역투 금지. 게임 용어는 한국 플레이어가 실제로 쓰는 말을 써. 말투 예: \"트럭 뒤에 한 명 기절\", \"나 살려줘!\", \"먼저 파밍하고 갈게\".",
        [Lang.Ru] = "- Говори как молодые русские геймеры в голосовом чате: коротко, по-простому, на «ты». Без канцелярита, книжных оборотов и кальки с других языков. Игровые термины — те, что реально используют русские игроки. Примеры тона: «один за грузовиком, в нокдауне», «подними меня!», «я сначала залутаюсь и подойду».",
    };

    private static readonly Dictionary<string, string> OutputOnly = new()
    {
        [Lang.En] = "- Output English only: no Chinese characters, Japanese kana or Korean.",
        [Lang.Zh] = "- Output Simplified Chinese only (player names, weapon models and common abbreviations may stay in Latin letters).",
        [Lang.Ja] = "- Output natural Japanese only (kana and Japanese kanji; player names, weapon models and common abbreviations may stay in Latin letters). Never leave Chinese wording in the answer.",
        [Lang.Ko] = "- Output Korean written in Hangul only (player names, weapon models and common abbreviations may stay in Latin letters). Chinese nicknames are translated or spelled in Hangul, never left in Chinese characters.",
        [Lang.Ru] = "- Output Russian written in Cyrillic only (player names, weapon models and common abbreviations may stay in Latin letters). Chinese nicknames are translated or spelled in Cyrillic, never left in Chinese characters.",
    };

    private static readonly Dictionary<string, string> SourceTone = new()
    {
        [Lang.En] = "- English fillers and tags (like, you know, though, I mean, man, dude) are tone, not words: say them the way the target language does, or drop them.",
        [Lang.Zh] = "- Chinese particles and fillers (啊 吧 呢 嘛 呃 喽 哈) are tone, not words: turn them into the target language's tone or drop them.",
        [Lang.Ja] = "- Japanese fillers and sentence endings (えっと, なんか, ね, よ, さ, じゃん) are tone, not words: carry the tone over or drop them.",
        [Lang.Ko] = "- Korean fillers (음, 그, 뭐, 있잖아) and endings are tone, not words: carry the tone over or drop them.",
        [Lang.Ru] = "- Russian fillers (ну, э, короче, типа, как бы, блин) are tone, not words: carry the tone over or drop them.",
    };

    private static readonly Dictionary<string, string> SourceSlang = new()
    {
        [Lang.Zh] = "- Chinese gamer slang: 吃 / 舔 / 舔包 / 摸 mean loot, never eat (only 吃饭 is food). 肥 = loaded with loot. 人机 = AI bots. 拉我 / 扶我 = revive me (not pull). 我去 + a place or action = I'm going (only a standalone 我去！ is an exclamation). 寄了 / G了 = done for. 撞车 = queuing at the same moment to share a lobby. The Chinese is speech-to-text: when a word makes no sense, read it by its sound (景观 may be 军官, 房价 may be 放假).",
        [Lang.Ja] = "- Japanese gamer slang: 起こして = revive me. 漁る = loot. ワンパン = one shot away from dying. 詰める = push. 引く = fall back. ダウン = knocked but revivable; やった / キル = killed.",
        [Lang.Ko] = "- Korean gamer slang: 살려줘 = revive me. 파밍 = loot. 딸피 = very low health. 푸시 / 밀어 = push. 빼 = fall back. 기절 = knocked but revivable; 죽음 / 킬 = dead.",
        [Lang.Ru] = "- Russian gamer slang: подними / реснуть = revive me. лутать = loot. ваншотный = one shot away from dying. пушим = push. отходим = fall back. нокнул / в ноке = downed but revivable; убил / минус = killed. эвак / эксфил = exfil.",
    };

    /// <summary>中英以外组合的提示词。</summary>
    private (string System, string User) BuildGenericMessages(string text, Direction direction, IReadOnlyList<string> recentContext)
    {
        var source = Lang.Get(direction.From).EnglishName;
        var target = direction.To == Lang.Zh ? "Simplified Chinese" : Lang.Get(direction.To).EnglishName;
        var sb = new StringBuilder()
            .AppendLine($"You relay voice chat between teammates playing {_glossary.GameEn}, live. Say the {source} message again in {target}, the way a {Gamer[direction.To]} gamer would actually say it on voice chat.")
            .AppendLine("The message comes from speech recognition of noisy in-game voice chat, so some words may be misheard.")
            .AppendLine("Sound human, not translated:")
            .AppendLine("- Carry over the meaning, intent and tone, not the words. Rebuild the sentence freely; use the idioms, slang, fillers and sentence shapes natives really use in voice chat. Word-for-word translation is wrong even when it is grammatical.")
            .AppendLine("- Match the speaker's energy and register: hype stays hype, annoyed stays annoyed, a joke stays a joke, a curse stays a curse of the same strength. A short callout stays short.")
            .AppendLine(Style[direction.To])
            .AppendLine(OutputOnly[direction.To])
            .AppendLine(SourceTone[direction.From])
            .AppendLine("- Tone words must answer to something the speaker said: add no curses, exclamations, address words or slang the original doesn't have, and don't swap a plain game word for slang that means something else.")
            .AppendLine("Never change what is said:")
            .AppendLine("- Natural does not mean looser: every piece of information in the original stays, in the same sense.")
            .AppendLine("- Keep negations, directions (left/right/front/behind/floors), numbers, names, who-did-what, tense and conditions exactly. Don't add new facts, places, actions or advice, and don't drop any.")
            .AppendLine("- Relay, don't reply: never answer a question or comment on the message.")
            .AppendLine("- If the speaker corrects themselves (A, no, B), translate ONLY B. Speech recognition often drops the pause, so 'A no B' is also a self-correction.")
            .AppendLine("Game rules:")
            .AppendLine("- Keep the subject exactly: \"my armor is broken\" and \"his armor is broken\" are different. Downed (can be revived) is not dead. Already and not yet stay as said.")
            .AppendLine("- Do not turn ordinary words into game jargon; only use the word for extraction when the speaker clearly means exfil.");
        if (SourceSlang.TryGetValue(direction.From, out var slang)) sb.AppendLine(slang);
        sb.AppendLine("- If the message is an incomplete fragment, translate only the words that are there. Never invent the missing part or add a subject, place or action that was not said; a fragment that means nothing on its own is garbled.")
          .AppendLine("- Misheard words: fix a word only when the intended word is obvious from the sentence and the game context; otherwise keep close to what is there and lower the confidence.")
          .AppendLine("- Do not add profanity or slurs that are not in the original; tone down extreme insults (slurs, insults about family).");
        var relevant = RelevantTerms(_glossary, direction, text);
        if (SoundAlikeLine(direction) is { } alike) sb.AppendLine(alike);
        if (SameSoundLine(text, direction) is { } same) sb.AppendLine(same);
        if (relevant.Count > 0)
            sb.AppendLine("Glossary (use only if the word appears): " + string.Join("; ", relevant.Select(t => $"{t.Source} => {t.Target}")));
        if (recentContext.Count > 0)
            sb.AppendLine("Recent messages from the same speaker (context only, do not translate): " + string.Join(" | ", recentContext.TakeLast(4)));
        sb.AppendLine("Return JSON only: {\"t\": \"<translation>\", \"c\": \"high\" | \"low\" | \"garbled\"}")
          .AppendLine("c = high: the message is clear and the translation is reliable.")
          .AppendLine("c = low: some words were probably misheard, the translation is a best guess.")
          .AppendLine("c = garbled: the message is mostly unintelligible, a broken fragment, or not a real sentence (then t can be empty).");
        return (sb.ToString(), text);
    }

    // 只有简体中文用的字：日语译文里出现说明中文没翻干净
    private const string SimplifiedOnly = "这们么吗呢吧啥让说对进给过时还";

    /// <summary>整句只有型号缩写或要保留英文原名的词（AWP、M4、Vector）：韩语里本来就这么说，不算没翻。</summary>
    private static bool OnlyNames(string translation, IReadOnlySet<string>? keepWords)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(translation, @"[A-Za-z][A-Za-z']*").Select(m => m.Value).ToList();
        return words.Count > 0 && words.All(w => w.Length <= 5 && w.All(char.IsUpper) || keepWords?.Contains(w) == true)
            && !translation.Any(c => char.IsLetter(c) && c > 127);
    }

    /// <summary>韩语、俄语译文里不该有的汉字和假名：汉字就算原话里有也算（要保留原名的词除外），假名只算原话里没有的。</summary>
    private static string Leftover(string translation, string source, IReadOnlySet<string>? keepWords)
    {
        var rest = keepWords == null ? translation : keepWords.Where(w => w.Any(LanguageText.IsHan)).Aggregate(translation, (t, w) => t.Replace(w, ""));
        return new string(rest.Where(c => LanguageText.IsHan(c) || LanguageText.IsKana(c) && !source.Contains(c)).ToArray());
    }

    /// <summary>日语、韩语、俄语、中文目标的译文检查（原文里本来就有的字不算；韩语、俄语里的汉字例外，只放过要保留原名的词）。</summary>
    private static string? TargetProblem(string source, string translation, string target, IReadOnlySet<string>? keepWords = null)
    {
        bool Foreign(char c) => !source.Contains(c);
        if (target != Lang.Ru && translation.Any(c => LanguageText.IsCyrillic(c) && Foreign(c)))
            return "it contains Russian. Translate everything into the target language.";
        switch (target)
        {
            case Lang.Ru:
            {
                if (translation.Any(c => (LanguageText.IsKana(c) || LanguageText.IsHangul(c)) && Foreign(c)))
                    return "it contains Japanese or Korean. Output natural Russian only.";
                var left = Leftover(translation, source, keepWords);
                if (left.Length > 0)
                    return $"it contains Chinese or Japanese characters ({left}). Replace them with their Russian meaning or spell them in Cyrillic. Output Russian only.";
                return LanguageText.HasCyrillic(translation) || !translation.Any(char.IsLetter) || OnlyNames(translation, keepWords) ? null
                    : "it is not in Russian. Output Russian in Cyrillic only.";
            }
            case Lang.Ja:
                if (translation.Any(c => LanguageText.IsHangul(c) && Foreign(c)))
                    return "it contains Korean. Output natural Japanese only.";
                if (translation.Any(c => SimplifiedOnly.Contains(c) && Foreign(c))
                    || !LanguageText.HasKana(translation) && translation.Count(LanguageText.IsHan) >= 6)
                    return "it is still written in Chinese. Output natural Japanese only.";
                return null;
            case Lang.Ko:
                var rest = Leftover(translation, source, keepWords);
                // 点名是哪几个字，重翻时模型才会真的改（只说“有中文”它常原样再给一遍）
                if (rest.Length > 0)
                    return $"it contains Chinese or Japanese characters ({rest}). Replace them with their Korean meaning or spell them by sound in Hangul. Output Korean in Hangul only.";
                return LanguageText.HasHangul(translation) || !translation.Any(char.IsLetter) || OnlyNames(translation, keepWords) ? null
                    : "it is not in Korean. Output Korean in Hangul only.";
            default:
                return translation.Any(c => (LanguageText.IsKana(c) || LanguageText.IsHangul(c)) && Foreign(c))
                    ? "it still contains Japanese or Korean. Output Simplified Chinese only." : null;
        }
    }

    /// <summary>中英以外组合的语种判断提示词：自动判断写成了 auto 语言，指定识别写成了 forced 语言。</summary>
    internal string LanguageJudgePromptFor(string autoLanguage, string forcedLanguage)
    {
        var a = Lang.Get(autoLanguage).EnglishName;
        var f = Lang.Get(forcedLanguage).EnglishName;
        return $"You check speech recognition for team voice chat in {_glossary.GameEn}. Teammates speak {f} or {a}, " +
            $"over a compressed game voice channel{(string.IsNullOrWhiteSpace(_glossary.TeammateNote) ? "" : " (" + _glossary.TeammateNote.Trim().TrimEnd('.') + ")")}. " +
            $"The same short audio clip was transcribed twice: A) with automatic language detection, which wrote {a}; " +
            $"B) forced to write {f}. Find out which language was really spoken.\n" +
            $"How the two systems fail: when the speech is {f}, A usually writes odd {a} that imitates the SOUND of the {f} words " +
            $"and means something unrelated to B. When the speech is {a}, B either translates it (B means the same as A, or part of it) " +
            $"or imitates the SOUND of the {a} with odd {f}.\n" +
            $"So: B means the same as A -> {autoLanguage}. Meanings unrelated -> choose the transcription that is the more natural thing for a person to say; " +
            $"if A is everyday colloquial {a} (chat, swearing, fillers), choose {autoLanguage}.\n" +
            $"Reply JSON only: {{\"lang\": \"{forcedLanguage}\"}} or {{\"lang\": \"{autoLanguage}\"}}.";
    }

    /// <summary>同一段语音的两种读法，对方实际说的是不是指定识别的那种语言。</summary>
    public async Task<bool> SpokeForcedAsync(string autoReading, string autoLanguage, string forcedReading, string forcedLanguage, CancellationToken ct)
    {
        if (autoLanguage == Lang.Zh && forcedLanguage == Lang.En) return await SpokeEnglishAsync(autoReading, forcedReading, ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_cfg.RequestTimeoutMs);
        var messages = new List<object>
        {
            new { role = "system", content = LanguageJudgePromptFor(autoLanguage, forcedLanguage) },
            new { role = "user", content = $"{Lang.Get(autoLanguage).EnglishName} transcription: {autoReading}\n{Lang.Get(forcedLanguage).EnglishName} transcription: {forcedReading}" },
        };
        var (content, _, _) = await CompleteAsync(_cfg.LlmModel, LlmBody(messages), timeout.Token).ConfigureAwait(false);
        return content.Contains($"\"{forcedLanguage}\"", StringComparison.OrdinalIgnoreCase);
    }
}
