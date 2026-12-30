using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Pipeline;

namespace GVT.Core.Aliyun;

/// <summary>
/// 两种翻译方式，可在配置里切换做 A/B：
/// Mt  = qwen-mt-flash 专用翻译模型，原生术语干预，不会“回答”问题；
/// Llm = qwen-flash 等通用模型 + 规则提示词，可带最近几句上下文。
/// </summary>
public sealed partial class QwenTranslator : ITranslator
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(10),
    });

    /// <summary>qwen-mt 的领域说明（游戏名取自当前术语包）。</summary>
    internal string Domain =>
        $"Real-time voice chat between teammates in {_glossary.GameEn}. " +
        "Translate into short, natural, spoken gamer callouts. Preserve negations, directions (left/right/front/behind), floors, " +
        "numbers, who did what, tense and conditions exactly. If the speaker corrects themselves, keep only the corrected meaning.";

    private readonly DashScopeConfig _cfg;
    private readonly string _apiKey;
    private readonly Glossary _glossary;

    public QwenTranslator(DashScopeConfig cfg, string apiKey, Glossary glossary)
    {
        _cfg = cfg;
        _apiKey = apiKey;
        _glossary = glossary;
    }

    /// <summary>请求一次免费的模型列表接口，只为建立并保持连接。失败无所谓。</summary>
    public async Task WarmUpAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _cfg.CompatibleBaseUrl.TrimEnd('/') + "/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var cts = new CancellationTokenSource(5000);
            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    /// <summary>每个请求的用量（DashScopeServices 接上）。</summary>
    internal Action<Charge>? OnCharge { get; init; }

    public Task<TranslationResult> TranslateAsync(string text, Direction direction, IReadOnlyList<string> recentContext, CancellationToken ct)
        => TranslateAsync(text, direction, recentContext, tone: false, ct);

    public Task<TranslationResult> TranslateWithToneAsync(string text, Direction direction, IReadOnlyList<string> recentContext, CancellationToken ct)
        => TranslateAsync(text, direction, recentContext, tone: true, ct);

    /// <summary>语音合成认得的情绪标签（平静不加标签）。</summary>
    private static readonly string[] Emotions = ["excited", "angry", "panicked", "shouting", "sad", "amazed", "sarcastic"];

    // 追加在翻译提示词后面，只在发给队友、开了情绪播报时用；不改译文本身的要求
    private const string ToneInstruction =
        "Also add \"e\" to that JSON: the speaker's emotion as the words themselves show it, one of \"neutral\", \"excited\", \"angry\", " +
        "\"panicked\", \"shouting\", \"sad\", \"amazed\", \"sarcastic\". Ordinary callouts, questions and chat are \"neutral\"; " +
        "pick another only when the wording clearly shows it. \"e\" never changes the translation.";

    private async Task<TranslationResult> TranslateAsync(string text, Direction direction, IReadOnlyList<string> recentContext, bool tone, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_cfg.RequestTimeoutMs);
        try
        {
            if (_cfg.Translator == TranslatorKind.Mt)
            {
                var (content, i, o) = await CompleteAsync(_cfg.MtModel, BuildMtBody(text, direction), timeout.Token).ConfigureAwait(false);
                return Finish(text, Clean(content), TranslationConfidence.High, direction, i, o, _glossary.KeepOriginalWords());
            }

            var (system, user) = BuildLlmMessages(text, direction, recentContext);
            if (tone) system += ToneInstruction;
            var messages = new List<object> { new { role = "system", content = system }, new { role = "user", content = user } };
            var (c1, in1, out1) = await CompleteAsync(_cfg.LlmModel, LlmBody(messages), timeout.Token).ConfigureAwait(false);
            var (t1, conf1) = ParseJson(c1);
            t1 = Clean(t1);
            var keep = _glossary.KeepOriginalWords();
            var problem = conf1 is TranslationConfidence.Garbled ? null : Problem(text, t1, direction, keep) ?? InventedProblem(text, t1, direction);
            var emotion = tone ? ParseEmotion(c1) : "";
            if (problem == null) return new TranslationResult(t1, in1, out1, conf1) { Emotion = emotion };

            // 译文混进了另一种语言、只剩一串数字、或者凭空多出原句没有的游戏词：指出问题让模型重翻一次
            Log.Info($"译文不合格（{problem}），重翻：{text} → {t1}");
            messages.Add(new { role = "assistant", content = c1 });
            messages.Add(new { role = "user", content = "Your translation is invalid: " + problem + " Return the JSON again." });
            var (c2, in2, out2) = await CompleteAsync(_cfg.LlmModel, LlmBody(messages), timeout.Token).ConfigureAwait(false);
            var (t2, conf2) = ParseJson(c2);
            var result = Finish(text, Clean(t2), conf2, direction, in1 + in2, out1 + out2, keep);
            if (direction.To is Lang.Ko or Lang.Ru && result.Text.Any(LanguageText.IsHan))
                result = await SpellOutHanAsync(result, direction.To, keep, timeout.Token).ConfigureAwait(false);
            // 重翻后还是多出了原句没有的词：照常播报，但标成“可能是……”
            if (result.Confidence == TranslationConfidence.High && InventedProblem(text, result.Text, direction) != null)
                result = result with { Confidence = TranslationConfidence.Low };
            return result with { Emotion = emotion };
        }
        catch (DashScopeException ex) when (ex.Message.Contains("data_inspection_failed"))
        {
            // 平台审核拦截（多半是骂人的话）：不播报，也不当成故障
            return new TranslationResult("", 0, 0, TranslationConfidence.Blocked);
        }
    }

    /// <summary>
    /// 韩语、俄语译文里还剩汉字时（模型把“寻宝鼠”这类外号当专名留着，让它重翻也原样给回来）：
    /// 把那几个字单独翻过去再填回原处。要保留原名的队友名字不动。
    /// </summary>
    private async Task<TranslationResult> SpellOutHanAsync(TranslationResult result, string target, IReadOnlySet<string> keep, CancellationToken ct)
    {
        var text = result.Text;
        int inTok = result.InputTokens, outTok = result.OutputTokens;
        foreach (var run in System.Text.RegularExpressions.Regex.Matches(text, @"[\u3400-\u9FFF]+").Select(m => m.Value).Distinct().Where(r => !keep.Contains(r)).ToList())
        {
            var messages = new List<object>
            {
                new { role = "system", content = $"Write the Chinese word or nickname in natural {Lang.Get(target).EnglishName} (translate its meaning; spell it by sound only if it has none). Reply JSON only: {{\"t\": \"<{Lang.Get(target).EnglishName}>\"}}" },
                new { role = "user", content = run },
            };
            var (content, i, o) = await CompleteAsync(_cfg.LlmModel, LlmBody(messages), ct).ConfigureAwait(false);
            inTok += i;
            outTok += o;
            var spelled = Clean(ParseJson(content).Text);
            if (Lang.Get(target).Rules.Matches(spelled) && !spelled.Any(LanguageText.IsHan)) text = text.Replace(run, " " + spelled);
        }
        return result with { Text = System.Text.RegularExpressions.Regex.Replace(text, @"\s{2,}", " ").Trim(), InputTokens = inTok, OutputTokens = outTok };
    }

    // 两种认错法都要说清：英文被认成中文多是“按读音硬凑”；中文走指定英文那一路，常常是被直接翻译成通顺的英文
    // （只说“另一种读法是乱码”时，模型会把这种通顺的翻译当成对方真说了英文）。改动前先跑 GVT.Replay lang-eval 对比。
    internal string LanguageJudgePrompt =>
        $"You check speech recognition for team voice chat in {_glossary.GameEn}. Teammates speak English or Chinese, " +
        $"over a compressed game voice channel{(string.IsNullOrWhiteSpace(_glossary.TeammateNote) ? "" : " (" + _glossary.TeammateNote.Trim().TrimEnd('.') + ")")}. " +
        "The same short audio clip was transcribed twice: A) with automatic language detection, which wrote Chinese; " +
        "B) forced to write English. Find out which language was really spoken.\n" +
        "How the two systems fail: when the speech is English, A usually writes odd Chinese that imitates the SOUND of the English words " +
        "and means something unrelated to B. When the speech is Chinese, B either translates it (B means the same as A, or part of it) " +
        "or imitates the SOUND of the Chinese with odd English.\n" +
        "So: B means the same as A -> zh. Meanings unrelated -> choose the transcription that is the more natural thing for a person to say; " +
        "if A is everyday colloquial Chinese (chat, swearing, fillers), choose zh.\n" +
        "Reply JSON only: {\"lang\": \"en\"} or {\"lang\": \"zh\"}.";

    /// <summary>同一段语音的中文读法和英文读法，哪个才是对方真正说的。</summary>
    public async Task<bool> SpokeEnglishAsync(string chineseReading, string englishReading, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_cfg.RequestTimeoutMs);
        var messages = new List<object>
        {
            new { role = "system", content = LanguageJudgePrompt },
            new { role = "user", content = $"Chinese transcription: {chineseReading}\nEnglish transcription: {englishReading}" },
        };
        var (content, _, _) = await CompleteAsync(_cfg.LlmModel, LlmBody(messages), timeout.Token).ConfigureAwait(false);
        return content.Contains("\"en\"", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>重翻后仍不合格时的兜底：英文里的中文去掉；只剩数字的当没听清；中文里剩几个英文词可以接受。</summary>
    private static TranslationResult Finish(string source, string t, TranslationConfidence conf, Direction d, int inTok, int outTok, IReadOnlySet<string>? keep = null)
    {
        var problem = conf is TranslationConfidence.Garbled ? null : Problem(source, t, d, keep);
        if (problem == null) return new TranslationResult(t, inTok, outTok, conf);
        if (d.To == Lang.En && t.Any(c => LanguageText.IsEastAsian(c) || LanguageText.IsCyrillic(c)))
        {
            var stripped = System.Text.RegularExpressions.Regex.Replace(new string(t.Select(ch => LanguageText.IsEastAsian(ch) || LanguageText.IsCyrillic(ch) ? ' ' : ch).ToArray()), @"\s{2,}", " ").Trim(' ', ',', '，');
            // 去掉中文后句子断了（“short on the .”）就别发了，让用户再说一遍
            return stripped.Any(char.IsLetter) && !TranslationChannel.EndsWithFunctionWord(stripped)
                ? new TranslationResult(stripped, inTok, outTok, TranslationConfidence.Low)
                : new TranslationResult("", inTok, outTok, TranslationConfidence.Garbled);
        }
        if (IsOnlyNumber(t)) return new TranslationResult("", inTok, outTok, TranslationConfidence.Garbled);
        // 重翻后还完全不是目标语言：念出来只会是怪话，当没听清
        if (d.To == Lang.Ko && !LanguageText.HasHangul(t) && t.Any(char.IsLetter) && !OnlyNames(t, keep) || d.To == Lang.Ja && LanguageText.HasHangul(t)
            || d.To == Lang.Ru && !LanguageText.HasCyrillic(t) && t.Any(char.IsLetter) && !OnlyNames(t, keep)
            || d.To == Lang.Zh && d.From != Lang.En && (LanguageText.HasKana(t) || LanguageText.HasHangul(t) || LanguageText.HasCyrillic(t)))
            return new TranslationResult("", inTok, outTok, TranslationConfidence.Garbled);
        return new TranslationResult(t, inTok, outTok, conf);
    }

    private static readonly System.Text.RegularExpressions.Regex NumberWords = new(
        @"\b(zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand|oh|o)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool IsOnlyNumber(string t) => t.Any(char.IsDigit) && !t.Any(char.IsLetter);

    /// <summary>英译中时译文里凭空多出原句没有的游戏词（多半是把半句话脑补完整了）：返回给模型看的问题说明。</summary>
    internal string? InventedProblem(string source, string translation, Direction d)
    {
        if (d != Direction.EnToZh || string.IsNullOrWhiteSpace(translation)) return null;
        var term = _glossary.InventedTerm(source, translation);
        return term == null ? null
            : $"it adds \"{term}\", which the original never says. Translate only the words that are there and never complete a cut-off sentence; if it is cut off, translate the part that was said and end with \"……\".";
    }

    /// <summary>检查译文是否合格；合格返回 null，否则返回给模型看的问题说明。</summary>
    internal static string? Problem(string source, string translation, Direction d, IReadOnlySet<string>? keepWords = null)
    {
        if (string.IsNullOrWhiteSpace(translation)) return null;
        if (IsOnlyNumber(translation))
        {
            // 原句里除了数字还有别的词，译文却只剩数字；或者凭空多出小数点、冒号（“301”→“301.201”，“oh four six”→“0.46”）
            var otherWords = System.Text.RegularExpressions.Regex.Matches(source, @"[A-Za-z']+").Count(m => !NumberWords.IsMatch(m.Value));
            bool sourceHasNumber = source.Any(char.IsDigit) || NumberWords.IsMatch(source) || source.Any(c => "零一二三四五六七八九十百千两".Contains(c))
                || LanguageText.HasHangul(source) && System.Text.RegularExpressions.Regex.IsMatch(source, "하나|둘|셋|넷|다섯|여섯|일곱|여덟|아홉|열|일|이|삼|사|오|육|칠|팔|구|십|백")
                || LanguageText.HasCyrillic(source) && System.Text.RegularExpressions.Regex.IsMatch(source.ToLowerInvariant(), @"\b(ноль|один|одна|два|две|три|четыре|пять|шесть|семь|восемь|девять|десять|двадцать|тридцать|сорок|пятьдесят|сто|тысяч)");
            var srcCore = source.TrimEnd('.', '!', '?', '。', '！', '？', '…', ' ');
            bool inventedPunct = translation.Count(c => c is '.' or ':') > srcCore.Count(c => c is '.' or ':');
            if (!sourceHasNumber || otherWords > 0 || inventedPunct)
                return "it is only a number, which is not what the message says. Translate the words, and keep numbers exactly as spoken.";
        }
        if (d.To == Lang.En)
            return translation.Any(TextUtil.IsCjk) ? "it still contains Chinese characters. Output natural English only."
                : translation.Any(LanguageText.IsEastAsian) ? "it still contains Japanese or Korean. Output natural English only."
                : LanguageText.HasCyrillic(translation) ? "it still contains Russian. Output natural English only." : null;
        if (d.To != Lang.Zh) return TargetProblem(source, translation, d.To, keepWords);
        if (TargetProblem(source, translation, Lang.Zh) is { } mixed) return mixed;
        var leftovers = System.Text.RegularExpressions.Regex.Matches(translation, @"[A-Za-z][A-Za-z']+")
            .Select(m => m.Value)
            .Where(w => !IsAllowedLatin(w, source) && keepWords?.Contains(w) != true && !(d.From != Lang.En && source.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return leftovers.Count > 0 ? $"it still contains English words ({string.Join(", ", leftovers)}). Output Simplified Chinese only." : null;
    }

    /// <summary>中文译文里允许保留的拉丁字母：缩写（DMZ、UAV、AI、OK）和原句里大写开头的专名（玩家名、枪名）。</summary>
    private static bool IsAllowedLatin(string w, string source)
    {
        if (w.All(c => !char.IsLetter(c) || char.IsUpper(c))) return true;
        if (!char.IsUpper(w[0])) return false;
        var idx = source.IndexOf(w, StringComparison.Ordinal);
        // 句首的大写词不算专名（Okay / Right / Jesus 之类）
        return idx > 0 && source[..idx].TrimEnd().Length > 0 && !".!?。！？…".Contains(source[..idx].TrimEnd()[^1]);
    }

    private Charge? _lastUsage;

    private async Task<(string Content, int In, int Out)> CompleteAsync(string model, object body, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(body);
        using var req = new HttpRequestMessage(HttpMethod.Post, _cfg.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // 半路取消（对方接着往下说了，推测的译文作废）：请求多半已经在平台上跑了，按上一次同类请求的用量算上
            if (_lastUsage is { } last && last.Model == model) Charge.Report(last, OnCharge);
            throw;
        }
        using var _ = resp;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new DashScopeException($"翻译请求失败 HTTP {(int)resp.StatusCode}: {Truncate(json, 300)}");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        int inTok = 0, outTok = 0;
        if (root.TryGetProperty("usage", out var u))
        {
            if (u.TryGetProperty("prompt_tokens", out var pt)) inTok = pt.GetInt32();
            if (u.TryGetProperty("completion_tokens", out var ctk)) outTok = ctk.GetInt32();
        }
        var charge = new Charge(ServiceKind.Translate, model, InputTokens: inTok, OutputTokens: outTok);
        _lastUsage = charge;
        Charge.Report(charge, OnCharge);
        return (content, inTok, outTok);
    }

    /// <summary>解析 {"t": 译文, "c": "high|low|garbled"}；模型偶尔不按格式输出时按普通文本处理。</summary>
    internal static (string Text, TranslationConfidence Confidence) ParseJson(string content)
    {
        var s = content.Trim();
        if (s.StartsWith("```")) s = s.Trim('`').Replace("json", "", StringComparison.OrdinalIgnoreCase).Trim();
        try
        {
            using var doc = JsonDocument.Parse(s);
            var r = doc.RootElement;
            // 模型偶尔把整个结果包进数组，或者把 t 写成数组/对象：都尽量取出文字
            if (r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0) r = r[0];
            if (r.ValueKind != JsonValueKind.Object) return (content, TranslationConfidence.High);
            static string Flatten(JsonElement e) => e.ValueKind switch
            {
                JsonValueKind.String => e.GetString() ?? "",
                JsonValueKind.Array => string.Join("", e.EnumerateArray().Select(Flatten)),
                JsonValueKind.Object => e.TryGetProperty("t", out var inner) ? Flatten(inner) : string.Join("", e.EnumerateObject().Select(p => Flatten(p.Value))),
                _ => "",
            };
            var text = r.TryGetProperty("t", out var t) ? Flatten(t) : "";
            var c = r.TryGetProperty("c", out var cv) && cv.ValueKind == JsonValueKind.String ? cv.GetString() ?? "high" : "high";
            var conf = c.ToLowerInvariant() switch
            {
                "garbled" => TranslationConfidence.Garbled,
                "low" => TranslationConfidence.Low,
                _ => TranslationConfidence.High,
            };
            return (text, string.IsNullOrWhiteSpace(text) ? TranslationConfidence.Garbled : conf);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (content, TranslationConfidence.High);
        }
    }

    /// <summary>取回复里的 "e"：认得的情绪标签原样返回，平静、没给或格式不对都是空串。</summary>
    internal static string ParseEmotion(string content)
    {
        var m = System.Text.RegularExpressions.Regex.Match(content, "\"e\"\\s*:\\s*\"([A-Za-z]+)\"");
        var e = m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
        return Emotions.Contains(e) ? e : "";
    }

    /// <summary>只挑出这句话里真正出现的术语，避免整张术语表把模型往“撤离”之类的词上带。</summary>
    internal static List<(string Source, string Target)> RelevantTerms(Glossary glossary, Direction direction, string text)
        => glossary.TermsFor(direction)
            .Where(t => direction.From != Lang.En
                ? text.Contains(t.Source, direction.From == Lang.Zh ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                : System.Text.RegularExpressions.Regex.IsMatch(text, @"\b" + System.Text.RegularExpressions.Regex.Escape(t.Source) + @"\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .ToList();

    private object BuildMtBody(string text, Direction direction)
    {
        var terms = RelevantTerms(_glossary, direction, text).Select(t => new { source = t.Source, target = t.Target }).ToArray();
        var options = new Dictionary<string, object>
        {
            ["source_lang"] = "auto",
            ["target_lang"] = Lang.Get(direction.To).EnglishName,
            ["domains"] = Domain,
        };
        if (terms.Length > 0) options["terms"] = terms;
        return new
        {
            model = _cfg.MtModel,
            messages = new[] { new { role = "user", content = text } },
            translation_options = options,
        };
    }

    /// <summary>句子里和游戏词同音不同字的片段（拼音比对），单独点出来给模型。</summary>
    private string? SameSoundLine(string text, Direction direction)
    {
        if (direction.From != Lang.Zh) return null;
        var hot = _glossary.HotwordsFor(direction);
        var terms = _glossary.TermsFor(direction).Where(t => hot.ContainsKey(t.Source)).ToList();
        var found = SoundAlike.Find(text, terms.Select(t => t.Source));
        return found.Count == 0 ? null
            : "Sounds identical: " + string.Join("; ", found.Select(f => $"“{f.Heard}” is pronounced the same as the game word “{f.Word}” ({terms.First(t => t.Source == f.Word).Target})"))
              + ". Speech recognition often writes the everyday characters instead of the game word; if the sentence fits the game word at least as well, translate the game word.";
    }

    /// <summary>
    /// 我说中文时：识别常把游戏词写成同音字（嗅盐→秀颜、负鼠→附属），光看这句话里出现的术语对不上号，
    /// 所以把热词那几十个游戏词整张给模型，只用来认同音错字。
    /// </summary>
    private string? SoundAlikeLine(Direction direction)
    {
        if (direction.From != Lang.Zh) return null;
        var hot = _glossary.HotwordsFor(direction);
        var words = _glossary.TermsFor(direction).Where(t => hot.ContainsKey(t.Source))
            .DistinctBy(t => t.Target).Select(t => $"{t.Source} => {t.Target}").ToList();
        return words.Count == 0 ? null
            : "Team vocabulary (speech recognition often writes these with other characters that sound alike): " + string.Join("; ", words);
    }

    internal (string System, string User) BuildLlmMessages(string text, Direction direction, IReadOnlyList<string> recentContext)
    {
        if (direction != Direction.ZhToEn && direction != Direction.EnToZh) return BuildGenericMessages(text, direction, recentContext);
        bool toEn = direction == Direction.ZhToEn;
        var (src, tgt) = toEn ? ("Chinese", "English") : ("English", "Simplified Chinese");
        var relevant = RelevantTerms(_glossary, direction, text);
        var sb = new StringBuilder()
            .AppendLine($"You relay voice chat between teammates playing {_glossary.GameEn}, live. Say the {src} message again in {tgt}, the way a native {(toEn ? "English-speaking" : "Chinese")} gamer would actually say it on voice chat.")
            .AppendLine("The message comes from speech recognition of noisy in-game voice chat, so some words may be misheard.")
            .AppendLine("Sound human, not translated:")
            .AppendLine("- Carry over the meaning, intent and tone, not the words. Rebuild the sentence freely; use the idioms, slang, fillers and sentence shapes natives really use in voice chat. Word-for-word translation is wrong even when it is grammatical.")
            .AppendLine("- Match the speaker's energy and register: hype stays hype, annoyed stays annoyed, a joke stays a joke, a curse stays a curse of the same strength. A short callout stays short.")
            .AppendLine(toEn
                ? "- Talk like a young American gamer on comms right now: contractions (I'm, don't, gonna, wanna, gotta), dropped subjects only where natives drop them, casual words (yeah, nah, my bad, no way, real quick, gimme). No textbook phrasing, no stiff full sentences, no dated idioms (hit the hay, rain cats and dogs)."
                : "- 说成国内年轻玩家开黑时的大白话：短句、用词像朋友之间说话（“咱、俩、啥、搞、蹲、溜”这类说法比“我们、两个、什么、进行”更自然），该省主语就省；原话有多冲就多冲，别自己加戏。不要书面语、不要翻译腔（“我本来就是要这么做的”“这边可没那边舒服，不过”这种都不对），必须全部是中文，不要夹带英文单词（玩家名字和枪械型号除外）。")
            .AppendLine(toEn
                ? "- Chinese particles and fillers (啊 吧 呢 嘛 呃 喽 哈) are tone, not words: turn them into English tone (yeah, alright, uh, oh) or drop them."
                : "- English fillers and tags (like, you know, though, I mean, man, dude) are tone, not words: say them the Chinese way (就是、反正、不过、兄弟) or drop them. Put 不过/但是 where Chinese puts it, never at the end.")
            .AppendLine(toEn
                ? "- Tone words must answer to something the speaker said: add no curses, exclamations, address words (man, dude, bro) or slang terms the original doesn't have, and don't swap a plain game word for slang that means something else. Game actions stay the same action (拉我 = revive me, never pull; push stays push; units like 秒 / 米 stay)."
                : "- 语气词要对得上原话：原话没有 oh shit / fuck 就不要加“卧槽”，原话没有 alright / okay 就不要加“行/得”；原话没有“兄弟/哥们”就不要加；不要把普通的词换成意思不同的黑话，也不要加原话没有的评论或建议（比如“别硬刚”）。游戏动作和道具保持原样（grenade/nade = 雷，不是闪光）。")
            .AppendLine("Never change what is said:")
            .AppendLine("- Natural does not mean looser: every piece of information in the original stays, in the same sense.")
            .AppendLine("- Keep negations, directions (left/right/front/behind/floors), numbers, names, who-did-what, tense and conditions exactly. Don't add new facts, places, actions or advice, and don't drop any.")
            .AppendLine("- Relay, don't reply: never answer a question or comment on the message.")
            .AppendLine("- If the speaker corrects themselves (pattern: A... no, B / A, wait, B / A 不对 B / A 算了 B), translate ONLY B. Speech recognition often drops the pause, so 'A no B' is also a self-correction.");
        sb.AppendLine("Examples (stiff → natural):");
        if (toEn)
            sb.AppendLine("- OK，我要睡觉去喽，拜拜。 → not \"OK, I'm going to sleep, bye.\" but \"Alright, I'm heading to bed. Later!\"")
              .AppendLine("- 不容易啊！ → not \"It's not easy!\" but \"Ugh, that was rough!\"")
              .AppendLine("- 给了我一个问卷，说“你觉得上一场比赛有趣吗？” → not \"Gave me a survey, said: 'Did you find the last match fun?'\" but \"It gave me a survey asking if I had fun last match.\"")
              .AppendLine("- 嗯，还好吧，这两天不是很想打PVP。 → not \"Yeah, I'm good, just don't feel like PVP these past couple days.\" but \"Eh, I'm alright. Just not really feeling PVP lately.\"")
              .AppendLine("- 你想打点什么？打军官还是什么？ → \"What do you wanna hit? Officers or something?\"");
        else
            sb.AppendLine("- \"Not as nice over here as it is over there, though.\" → 不是“这边可没那边舒服，不过。”，而是“不过这边没那边舒服。”")
              .AppendLine("- \"All right, you know what.\" → 不是“好吧，你们知道的。”，而是“得，这样吧。”")
              .AppendLine("- \"Pretty sure.\" → 不是“挺确定的。”，而是“应该是吧。”")
              .AppendLine("- \"Oh, what the fuck just happened?\" → “卧槽，刚才啥情况？”")
              .AppendLine("- \"I'll catch you later. It was fun playing.\" → “回头再一起玩，今天打得挺开心。”");
        sb.AppendLine("Game rules:");
        if (toEn)
        {
            sb.AppendLine("- Keep the subject exactly. 我破甲了 = my armor is broken; 他破甲了 = he's cracked (his armor is broken).")
              .AppendLine("- 倒地/倒了 = downed (can be revived); 死/击杀 = dead/killed. 已经 = already, 还没 = not yet.")
              .AppendLine("- 拉我/扶我/救我 = revive me / pick me up. 跑/快跑/跑路 = run / get out of here (not exfil unless 撤离 is said).")
              .AppendLine("- 我去 + a place or action = I'm going (to ...). Only a standalone 我去！ is an exclamation.")
              .AppendLine("- Gamer slang: 吃 / 舔 / 舔包 / 摸 (吃东西, 去吃, 把他吃了, 吃完) mean loot / grab the loot, never eat (only 吃饭 is real food). 肥 = loaded with loot. 人机 = AI bots.")
              .AppendLine("- 寄了 / G了 = I'm cooked / we're done for (never write \"G\"). 被偷了 (a person) = got jumped / caught off guard, not sniped or robbed. 撞车 = two players queuing at the same moment to land in the same lobby. 贼 before an adjective = super.")
              .AppendLine("- 他妈 is a swear word, never \"he\". When a dropped subject is about something that happened to the speaker (掉线了, 被打倒了), it is \"I\". Use the recent messages to tell who or what a sentence is about.");
            sb.AppendLine("- Same-sounding mistakes: the Chinese is speech-to-text and often writes a word with other characters that sound alike (景观 for 军官, 房价 for 放假, 保险 for 好险, 快进 for 快捡). When a word makes no sense where it is, work out what was said from its pronunciation and the game context, and translate that. A sentence that already makes sense stays as written.");
        }
        else
        {
            sb.AppendLine("- down/downed = 倒地 (can be revived); dead/killed = 死了/击杀. already = 已经, not yet = 还没.")
              .AppendLine("- Keep what kind of action or time it is: couldn't shoot him = 没法开枪打他 / 打不着, not 打不死; bombing run = 轰炸, strafing = 扫射; Christmas night = 圣诞节晚上, not 平安夜. Don't fill in a noun the speaker left out (a red one = 一个红的, not 红甲).")
              .AppendLine("- Slang: baddies / bad guys = 敌人、对面 (not 怪). cat (a person) = 这家伙. \"on my X\" in a callout means an enemy is on or at my X. no bueno = 不妙.")
              .AppendLine("- Do not turn ordinary words into game jargon: only say 撤离 when the speaker clearly says exfil / extract.")
              .AppendLine("- Exclamations by meaning: \"Jesus\" / \"oh my god\" = 天哪 / 我的天; \"oh shit\" / \"what the fuck\" = 卧槽.");
        }
        sb.AppendLine("- If the message is an incomplete fragment, translate only the words that are there. Never invent the missing part or add a subject, place or action that was not said; a fragment that means nothing on its own is garbled.")
          .AppendLine(toEn
              ? "  Example: 他们正要去 → They're heading to… (not 'heading to exfil'). 我又要当 → And now I gotta be the… (never guess what comes next)."
              : "  Example: \"They're headed to get.\" → 他们正要去拿…… (not 去撤离点). A sentence that is really cut off ends with ……; a complete sentence never does.");
        sb.AppendLine("- Misheard words: fix a word only when the intended word is obvious from the sentence and the game context; otherwise keep close to what is there and lower the confidence.")
          .AppendLine("- Do not add profanity or slurs that are not in the original; tone down extreme insults (slurs, insults about family).");
        if (SoundAlikeLine(direction) is { } alike) sb.AppendLine(alike);
        if (SameSoundLine(text, direction) is { } same) sb.AppendLine(same);
        if (relevant.Count > 0)
            sb.AppendLine("Glossary (use only if the word appears): " + string.Join("; ", relevant.Select(t => $"{t.Source} => {t.Target}{(toEn || t.Target.Any(TextUtil.IsCjk) ? "" : " (a name: keep it in English)")}")));
        if (recentContext.Count > 0)
            sb.AppendLine("Recent messages from the same speaker (context only, do not translate): " + string.Join(" | ", recentContext.TakeLast(4)));
        sb.AppendLine("Return JSON only: {\"t\": \"<translation>\", \"c\": \"high\" | \"low\" | \"garbled\"}")
          .AppendLine("c = high: the message is clear and the translation is reliable.")
          .AppendLine("c = low: some words were probably misheard, the translation is a best guess.")
          .AppendLine("c = garbled: the message is mostly unintelligible, a broken fragment, or not a real sentence (then t can be empty).");

        return (sb.ToString(), text);
    }

    /// <summary>
    /// 提示词指纹：两个方向的提示词模板（不带术语和上下文）+ 翻译方式 + 模型 + 请求参数的哈希。
    /// 回归测试结果里记下它，一眼看出跑的是哪一版提示词；改提示词或换模型，指纹就变。
    /// </summary>
    public string PromptFingerprint()
    {
        var empty = new Glossary { GameEn = "<game>" };
        var t = new QwenTranslator(_cfg, "", empty);
        var parts = new StringBuilder()
            .Append(_cfg.Translator).Append('|')
            .Append(_cfg.Translator == TranslatorKind.Mt ? _cfg.MtModel : _cfg.LlmModel).Append('|')
            .Append(JsonSerializer.Serialize(LlmBody(new List<object>()))).Append('|')
            .Append(t.Domain).Append('|')
            .Append(t.BuildLlmMessages("", Direction.ZhToEn, Array.Empty<string>()).System).Append('|')
            .Append(t.BuildLlmMessages("", Direction.EnToZh, Array.Empty<string>()).System);
        return Quality.Regression.ShortHash(parts.ToString())[..8];
    }

    private object LlmBody(List<object> messages) => new
    {
        model = _cfg.LlmModel,
        temperature = 0.0,
        enable_thinking = false,
        response_format = new { type = "json_object" },
        messages,
    };

    private static string Clean(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '“' && s[^1] == '”')) s = s[1..^1].Trim();
        return s;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
