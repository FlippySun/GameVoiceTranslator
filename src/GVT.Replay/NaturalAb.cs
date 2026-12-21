using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Pipeline;

/// <summary>
/// 译文像不像真人说的：用真实对局里识别出的句子（我说的中文、队友说的英文），按“模型@提示词”的组合各翻一遍，
/// 再让两个不参赛的大模型以母语玩家的身份盲评（打乱顺序、不告诉是谁翻的）：
///   自然度 n：像不像母语玩家在语音里真会说的话（10 = 完全像真人，1 = 一听就是机翻）
///   准确度 a：意思有没有走样（否定、方向、数字、谁干了什么；多加或漏掉信息都扣分）
/// 同时记下每次翻译的耗时和 token。提示词：old = 1.0.5 的提示词，new = 当前代码里的提示词。
/// </summary>
static class NaturalAb
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

    private sealed record Item(string Source, Direction Dir);
    private sealed record Output(string Text, double Ms, int In, int Out, string? Error);

    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, string key, string dir, string[] variants, string[] judges, int perDir, int parallel, string outPath, string cachePath)
    {
        var items = Sample(dir, Direction.ZhToEn, perDir).Concat(Sample(dir, Direction.EnToZh, perDir)).ToList();
        Console.WriteLine($"{items.Count(i => i.Dir == Direction.ZhToEn)} 句中文、{items.Count(i => i.Dir == Direction.EnToZh)} 句英文；组合：{string.Join(", ", variants)}；评委：{string.Join(", ", judges)}");
        var translator = new QwenTranslator(cfg.DashScope, key, glossary);

        // 翻译结果缓存在文件里：改了某个组合的提示词或加新组合时，别的不用重翻
        var cache = File.Exists(cachePath)
            ? JsonSerializer.Deserialize<Dictionary<string, Output>>(File.ReadAllText(cachePath)) ?? new()
            : new Dictionary<string, Output>();
        string CacheKey(string v, Item it) => v + "\u0001" + (!v.EndsWith("@old") ? translator.PromptFingerprint() : "") + "\u0001" + it.Source;

        var sem = new SemaphoreSlim(parallel);
        var outputs = new Dictionary<(string, Item), Output>();
        var jobs = new List<Task>();
        foreach (var v in variants)
            foreach (var it in items)
                jobs.Add(Task.Run(async () =>
                {
                    var ck = CacheKey(v, it);
                    lock (cache) if (cache.TryGetValue(ck, out var hit) && hit.Error == null) { lock (outputs) outputs[(v, it)] = hit; return; }
                    await sem.WaitAsync();
                    try
                    {
                        var o = await TranslateAsync(cfg.DashScope, key, translator, glossary, v, it);
                        lock (outputs) outputs[(v, it)] = o;
                        lock (cache) cache[ck] = o;
                    }
                    finally { sem.Release(); }
                }));
        await Progress(jobs, "翻译");
        File.WriteAllText(cachePath, JsonSerializer.Serialize(cache));

        // 盲评：同一句的所有译文打乱顺序一起给评委，相对比较更稳定
        var scores = new Dictionary<(string Judge, string Variant, Item), (int N, int A)>();
        var rnd = new Random(7);
        jobs.Clear();
        foreach (var it in items)
        {
            var labels = variants.OrderBy(_ => rnd.Next()).ToList();
            foreach (var judge in judges)
                jobs.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync();
                    try
                    {
                        var r = await JudgeAsync(cfg.DashScope, key, glossary, judge, it, labels.Select(v => outputs[(v, it)].Text).ToList());
                        lock (scores) for (int i = 0; i < labels.Count; i++) if (r[i] is var s && s.N > 0) scores[(judge, labels[i], it)] = s;
                    }
                    catch (Exception ex) { Console.WriteLine($"\n评委 {judge} 出错：{ex.Message.Split('\n')[0]}"); }
                    finally { sem.Release(); }
                }));
        }
        await Progress(jobs, "评分");

        using (var w = new StreamWriter(outPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("dir\tsource\tvariant\ttranslation\tms\t" + string.Join("\t", judges.Select(j => j + "_n\t" + j + "_a")));
            foreach (var it in items)
                foreach (var v in variants)
                {
                    var o = outputs[(v, it)];
                    w.WriteLine($"{(it.Dir == Direction.ZhToEn ? "zh2en" : "en2zh")}\t{Tsv(it.Source)}\t{v}\t{Tsv(o.Error ?? o.Text)}\t{o.Ms:F0}\t" +
                                string.Join("\t", judges.Select(j => scores.TryGetValue((j, v, it), out var s) ? $"{s.N}\t{s.A}" : "\t")));
                }
        }
        Console.WriteLine("逐句结果：" + outPath);

        foreach (var d in new[] { Direction.ZhToEn, Direction.EnToZh })
        {
            Console.WriteLine($"\n== {(d == Direction.ZhToEn ? "我说的中文 → 英文" : "队友的英文 → 中文")} ==");
            Console.WriteLine("组合                          自然度  准确度  意思走样  P50ms  P90ms  输入tok 输出tok 失败");
            foreach (var v in variants)
            {
                var its = items.Where(i => i.Dir == d).ToList();
                var ss = (from it in its from j in judges where scores.ContainsKey((j, v, it)) select scores[(j, v, it)]).ToList();
                var os = its.Select(it => outputs[(v, it)]).ToList();
                var ms = os.Where(o => o.Error == null).Select(o => o.Ms).OrderBy(x => x).ToList();
                double P(double p) => ms.Count == 0 ? double.NaN : ms[Math.Min(ms.Count - 1, (int)(ms.Count * p))];
                Console.WriteLine($"{v,-28} {Avg(ss.Select(s => s.N)),6:F2} {Avg(ss.Select(s => s.A)),7:F2} {(ss.Count == 0 ? 0 : ss.Count(s => s.A <= 5) / (double)ss.Count),8:P0} {P(0.5),6:F0} {P(0.9),6:F0} {Avg(os.Select(o => o.In)),7:F0} {Avg(os.Select(o => o.Out)),7:F0} {os.Count(o => o.Error != null),4}");
            }
        }
        return 0;
    }

    private static double Avg(IEnumerable<int> xs) { var l = xs.ToList(); return l.Count == 0 ? double.NaN : l.Average(); }
    private static string Tsv(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static async Task Progress(List<Task> jobs, string what)
    {
        while (jobs.Any(j => !j.IsCompleted))
        {
            await Task.WhenAny(Task.WhenAll(jobs), Task.Delay(5000));
            Console.Write($"\r  {what} {jobs.Count(j => j.IsCompleted)}/{jobs.Count}");
        }
        Console.WriteLine();
    }

    /// <summary>真实对局里识别出的句子：去重，太短的（OK、走吧）不要；提示词示例里用过的句子排除，免得“背答案”。</summary>
    private static List<Item> Sample(string dir, Direction d, int n)
    {
        var tag = d == Direction.ZhToEn ? "-send-" : "-recv-";
        var examples = new[] { "睡觉去喽", "不容易啊", "问卷", "不是很想打PVP", "打军官", "Not as nice over here", "you know what", "Pretty sure", "what the fuck just happened", "catch you later" };
        var all = Directory.GetFiles(dir, "*.txt").Where(f => f.Contains(tag)).OrderBy(f => f)
            .Select(f => File.ReadAllText(f).Trim())
            .Where(t => d == Direction.ZhToEn ? t.Count(TextUtil.IsCjk) >= 5 : t.Split(' ').Length >= 4 && !t.Any(TextUtil.IsCjk))
            .Where(t => !examples.Any(e => t.Contains(e, StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToList();
        var step = Math.Max(1, all.Count / n);
        return all.Where((_, i) => i % step == 0).Take(n).Select(t => new Item(t, d)).ToList();
    }

    // ---------- 翻译 ----------

    private static async Task<Output> TranslateAsync(DashScopeConfig dc, string key, QwenTranslator translator, Glossary glossary, string variant, Item it)
    {
        var at = variant.LastIndexOf('@');
        var model = variant[..at];
        var prompt = variant[(at + 1)..];
        var (system, user) = prompt == "old" ? LegacyMessages(glossary, it.Source, it.Dir) : translator.BuildLlmMessages(it.Source, it.Dir, Array.Empty<string>());
        var messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } };
        try
        {
            var (content, ms, i, o) = await ChatAsync(dc, key, model, messages, json: true);
            var (t, _) = QwenTranslator.ParseJson(content);
            t = t.Trim().Trim('"', '“', '”').Trim();
            if (prompt == "polish" && t.Length > 0)
            {
                // 两步：先按新提示词翻，再让同一个模型把译文改得更像母语玩家说的话
                var (ps, pu) = BuildPolishMessages(glossary, it.Source, t, it.Dir);
                var (c2, ms2, i2, o2) = await ChatAsync(dc, key, model, new object[] { new { role = "system", content = ps }, new { role = "user", content = pu } }, json: true);
                var (t2, _) = QwenTranslator.ParseJson(c2);
                t2 = t2.Trim().Trim('"', '“', '”').Trim();
                return new Output(t2.Length > 0 ? t2 : t, ms + ms2, i + i2, o + o2, null);
            }
            return new Output(t, ms, i, o, null);
        }
        catch (Exception ex)
        {
            return new Output("", 0, 0, 0, "<错误 " + ex.Message.Split('\n')[0] + ">");
        }
    }

    /// <summary>OpenAI 兼容接口调一次。千问关掉思考；别的模型不认识的参数被拒时去掉再试一次。</summary>
    internal static async Task<(string Content, double Ms, int In, int Out)> ChatAsync(DashScopeConfig dc, string key, string model, object[] messages, bool json)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var body = new Dictionary<string, object> { ["model"] = model, ["temperature"] = 0.0, ["messages"] = messages };
            if (attempt == 0)
            {
                if (json) body["response_format"] = new { type = "json_object" };
                body["enable_thinking"] = false;
            }
            using var req = new HttpRequestMessage(HttpMethod.Post, dc.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var sw = Stopwatch.StartNew();
            using var resp = await Http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            var ms = sw.Elapsed.TotalMilliseconds;
            if (!resp.IsSuccessStatusCode)
            {
                if (attempt == 0 && (int)resp.StatusCode == 400) continue;
                throw new Exception($"HTTP {(int)resp.StatusCode}: {text[..Math.Min(200, text.Length)]}");
            }
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            int i = 0, o = 0;
            if (root.TryGetProperty("usage", out var u))
            {
                if (u.TryGetProperty("prompt_tokens", out var pt)) i = pt.GetInt32();
                if (u.TryGetProperty("completion_tokens", out var ct)) o = ct.GetInt32();
            }
            return (content, ms, i, o);
        }
        throw new InvalidOperationException();
    }

    // ---------- 评分 ----------

    private static async Task<(int N, int A)[]> JudgeAsync(DashScopeConfig dc, string key, Glossary glossary, string judge, Item it, List<string> candidates)
    {
        bool toEn = it.Dir == Direction.ZhToEn;
        var labels = candidates.Select((_, i) => ((char)('A' + i)).ToString()).ToList();
        var system = toEn
            ? $"You are a native American English speaker who plays a lot of online shooters like {glossary.GameEn} with voice chat. " +
              "A Chinese teammate's words were machine-translated into English and will be spoken to you by text-to-speech. " +
              "You will see the original Chinese (transcribed from speech, so it may contain filler words) and several English versions."
            : $"你是在中国大陆长大的年轻玩家，常玩 {glossary.GameEn} 这类射击游戏并开语音。英语队友说的话被机器翻译成中文，再用语音读给你听。" +
              "下面是队友的英文原话（语音识别出来的，可能有口头语）和几种中文译文。请用中文母语者的标准评判。";
        system += "\nRate every version on two 1-10 scales:\n" +
                  "n (naturalness): would a native speaker really say exactly this on voice chat while gaming? 10 = completely natural, sounds like a real person; 5 = understandable but clearly translated / stiff; 1 = robotic machine translation.\n" +
                  "a (accuracy): does it keep the full meaning and intent of the original (negations, directions, numbers, names, who did what, tense, tone)? Penalize added facts, missing parts, and answering instead of relaying. 10 = same meaning.\n" +
                  "Judge each version on its own merits; identical versions get identical scores. Empty versions get n=1, a=1.\n" +
                  "Reply JSON only, like {\"A\": {\"n\": 7, \"a\": 9}, \"B\": {\"n\": 4, \"a\": 10}}";
        var user = new StringBuilder().AppendLine((toEn ? "Original Chinese: " : "英文原话：") + it.Source);
        for (int i = 0; i < candidates.Count; i++) user.AppendLine($"{labels[i]}: {(string.IsNullOrWhiteSpace(candidates[i]) ? "(empty)" : candidates[i])}");
        var (content, _, _, _) = await ChatAsync(dc, key, judge, new object[] { new { role = "system", content = system }, new { role = "user", content = user.ToString() } }, json: true);
        var s = content.Trim();
        var start = s.IndexOf('{'); var end = s.LastIndexOf('}');
        using var doc = JsonDocument.Parse(s[start..(end + 1)]);
        return labels.Select(l => doc.RootElement.TryGetProperty(l, out var e) && e.TryGetProperty("n", out var n) && e.TryGetProperty("a", out var a)
            ? (Num(n), Num(a)) : (0, 0)).ToArray();
        static int Num(JsonElement e) => e.ValueKind == JsonValueKind.Number ? (int)Math.Round(e.GetDouble()) : int.TryParse(e.GetString(), out var v) ? v : 0;
    }

    /// <summary>润色：把初译改得更像母语玩家在语音里说的话（“先翻再润色”两步法；实测没有更自然，软件里没用）。</summary>
    private static (string System, string User) BuildPolishMessages(Glossary glossary, string source, string draft, Direction direction)
    {
        bool toEn = direction == Direction.ZhToEn;
        var (src, tgt) = toEn ? ("Chinese", "English") : ("English", "Simplified Chinese");
        var system = new StringBuilder()
            .AppendLine($"You polish lines for live voice chat between teammates playing {glossary.GameEn}. You get what a teammate said in {src} (from speech recognition) and a draft {tgt} version that will be spoken aloud.")
            .AppendLine($"Rewrite the draft so it sounds exactly like a native {(toEn ? "young American" : "young Mainland Chinese")} gamer would say it on voice chat: natural word choice, rhythm and tone, no translationese.")
            .AppendLine("Keep every piece of meaning: negations, directions, numbers, names, who did what, tense, conditions. Add nothing, drop nothing, and add no curses, exclamations or fillers that the original doesn't have.")
            .AppendLine("If the draft gets the meaning wrong, fix it from the original. If it already sounds native, return it unchanged.")
            .AppendLine(toEn ? "Output English only." : "只输出简体中文，不要夹带英文单词（玩家名字和枪械型号除外）。")
            .AppendLine("Return JSON only: {\"t\": \"<final line>\"}")
            .ToString();
        return (system, $"Original: {source}\nDraft: {draft}");
    }
    // ---------- 1.0.5 的提示词（对照组，原样保留） ----------

    private static (string System, string User) LegacyMessages(Glossary glossary, string text, Direction direction)
    {
        bool toEn = direction == Direction.ZhToEn;
        var (src, tgt) = toEn ? ("Chinese", "English") : ("English", "Simplified Chinese");
        var relevant = QwenTranslator.RelevantTerms(glossary, direction, text);
        var sb = new StringBuilder()
            .AppendLine($"You are a real-time voice interpreter for teammates playing {glossary.GameEn}. Translate the message from {src} into {tgt}.")
            .AppendLine("The message comes from speech recognition of noisy in-game voice chat, so some words may be misheard.")
            .AppendLine("Rules:")
            .AppendLine("- Translate faithfully. Never answer questions, never comment, never add advice, emotions, idioms or details that are not in the original.")
            .AppendLine("- Keep it short and spoken.")
            .AppendLine(toEn
                ? "- Sound like a real American gamer on voice chat: contractions (I'm, don't, gonna, wanna), casual words, no textbook phrasing."
                : "- 输出自然口语化的简体中文，必须全部是中文，不要夹带英文单词（玩家名字和枪械型号除外）。")
            .AppendLine("- Preserve negations, directions (left/right/front/behind/floors), numbers, who-did-what, tense and conditions exactly.")
            .AppendLine("- If the speaker corrects themselves (pattern: A... no, B / A, wait, B / A 不对 B / A 算了 B), translate ONLY B. Speech recognition often drops the pause, so 'A no B' is also a self-correction.");
        if (toEn)
        {
            sb.AppendLine("- Keep the subject exactly. 我破甲了 = my armor is broken; 他破甲了 = he's cracked (his armor is broken).")
              .AppendLine("- 倒地/倒了 = downed (can be revived); 死/击杀 = dead/killed. 已经 = already, 还没 = not yet.")
              .AppendLine("- 拉我/扶我/救我 = revive me / pick me up. 跑/快跑/跑路 = run / get out of here (not exfil unless 撤离 is said).")
              .AppendLine("- 我去 + a place or action = I'm going (to ...). Only a standalone 我去！ is an exclamation.")
              .AppendLine("- Gamer slang: 吃 / 舔 / 舔包 / 摸 (吃东西, 去吃, 把他吃了, 吃完) mean loot / grab the loot, never eat (only 吃饭 is real food). 肥 = loaded with loot. 人机 = AI bots.");
        }
        else
        {
            sb.AppendLine("- down/downed = 倒地 (can be revived); dead/killed = 死了/击杀. already = 已经, not yet = 还没.")
              .AppendLine("- Do not turn ordinary words into game jargon: only say 撤离 when the speaker clearly says exfil / extract.")
              .AppendLine("- Translate idioms, slang and exclamations by meaning, not word by word (an exclamation like \"Jesus\" or \"oh my god\" is 天哪 / 我的天).");
        }
        sb.AppendLine("- If the message is an incomplete fragment, translate only the words that are there. Never invent the missing part or add a subject, place or action that was not said; a fragment that means nothing on its own is garbled.")
          .AppendLine(toEn
              ? "  Example: 他们正要去 → They're heading to… (not 'heading to exfil')."
              : "  Example: \"They're headed to get.\" → 他们正要去拿…… (not 去撤离点). A cut-off sentence ends with ……");
        sb.AppendLine("- Misheard words: fix a word only when the intended word is obvious from the sentence and the game context; otherwise translate what is there literally and lower the confidence.")
          .AppendLine("- Do not add profanity or slurs that are not in the original; tone down extreme insults.");
        if (relevant.Count > 0)
            sb.AppendLine("Glossary (use only if the word appears): " + string.Join("; ", relevant.Select(t => $"{t.Source} => {t.Target}{(toEn || t.Target.Any(TextUtil.IsCjk) ? "" : " (a name: keep it in English)")}")));
        sb.AppendLine("Return JSON only: {\"t\": \"<translation>\", \"c\": \"high\" | \"low\" | \"garbled\"}")
          .AppendLine("c = high: the message is clear and the translation is reliable.")
          .AppendLine("c = low: some words were probably misheard, the translation is a best guess.")
          .AppendLine("c = garbled: the message is mostly unintelligible, a broken fragment, or not a real sentence (then t can be empty).");
        return (sb.ToString(), text);
    }
}
