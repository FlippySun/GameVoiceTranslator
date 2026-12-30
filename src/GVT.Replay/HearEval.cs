using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Feedback;
using NAudio.Wave;

/// <summary>
/// “听得准不准”：从历史记录里抽队友语音，用几个能直接听音频、且不参与对比的模型定标准答案，
/// 再分清当时是听错了还是听对了但翻错了，同时比较几种识别方案。
///   hear-cases --since yyyyMMdd --n 300 --out cases.tsv
///   hear-run   cases.tsv          （结果缓存在同目录的 results.json，可中断后续跑）
///   hear-score cases.tsv          （输出 scored.tsv 和汇总）
/// </summary>
static class HearEval
{
    private static readonly string[] Judges = ["qwen3.5-omni-plus", "qwen3.8-omni-flash", "qwen3-omni-flash"];
    private const string Arbiter = "qwen3.8-max";

    private sealed record Candidate(string Name, string Model, string? Language, bool Hotwords, bool Vocabulary, int Weight = 4, bool Scene = false);

    private static readonly Candidate[] Candidates =
    [
        new("q3-auto", "qwen3-asr-flash-realtime", null, false, false),
        new("q3-en", "qwen3-asr-flash-realtime", "en", false, false),
        new("msg-hot", "qwen-audio-3.1-asr-flash-message", "en", true, false),
        new("stream-hot", "qwen-audio-3.1-asr-flash-streaming", "en", true, false),
        new("v30-hot", "qwen-audio-3.0-asr-flash-streaming", "en", true, false),
        new("fun-hot", "fun-asr-realtime", "en", false, true),
        new("msg-plain", "qwen-audio-3.1-asr-flash-message", "en", false, false),
        new("msg-hot1", "qwen-audio-3.1-asr-flash-message", "en", true, false, Weight: 1),
        new("q3-ctx", "qwen3-asr-flash-realtime", null, false, false, Scene: true),
        new("q3-offline", "qwen3-asr-flash", null, false, false),
        new("qa30-offline-hot", "qwen-audio-3.0-asr-flash", "en", true, false, Weight: 2),
    ];

    private sealed record Case(string Key, string Wav, double Seconds, string Outcome, string Recognized, string Translation);

    public static int Cases(string logDir, string since, int count, string outPath)
    {
        var recordings = new HistoryLog.RecordingIndex(Path.Combine(logDir, "utterances"));
        var all = new List<Case>();
        foreach (var session in HistoryLog.ListSessions(logDir, 1000).Where(s => string.CompareOrdinal(s.Session, since) >= 0).OrderBy(s => s.Start))
            foreach (var (time, r) in HistoryLog.Load(session.FilePath))
            {
                // 播报过的和因为“听不成话”丢掉的队友英文；语气词、重复、队友说中文的不算
                if (r.Channel != "接收" || r.Outcome is not ("done" or "garbled") || r.Languages != "en>zh") continue;
                if (recordings.Find(session.Start, "接收", r.Id, time) is not { } wav) continue;
                all.Add(new Case($"{session.Session}#{r.Id}", wav, r.AudioSeconds, r.Outcome, Clean(r.Source), Clean(r.Translation)));
            }
        var random = new Random(20261230);
        var picked = all.OrderBy(_ => random.Next()).Take(count).OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllLines(outPath, new[] { "key\twav\tseconds\toutcome\trecognized\ttranslation" }
            .Concat(picked.Select(c => string.Join('\t', c.Key, c.Wav, c.Seconds.ToString("F2"), c.Outcome, c.Recognized, c.Translation))), new UTF8Encoding(true));
        Console.WriteLine($"符合条件 {all.Count} 句，抽 {picked.Count} 句（合计 {picked.Sum(c => c.Seconds):F0} 秒）→ {outPath}");
        return 0;
    }

    /// <summary>
    /// 指定英文那一路真正起作用的句子：日志里“二选一”最后用了英文读法的。识别结果记当时用的那份英文。
    /// outcome 记 forced：这组只比听得准不准，不判翻译。
    /// </summary>
    public static int ForcedCases(string logDir, string since, string outPath)
    {
        var recordings = new HistoryLog.RecordingIndex(Path.Combine(logDir, "utterances"));
        var line = new Regex(@"^(\d\d:\d\d:\d\d\.\d{3}) \[INFO\] 接收#(\d+) 语种 \S+?：.* / (?:指定 en 的|英文)读法：(.*) → (?:judge→en|short→en|other→en)$");
        var all = new List<Case>();
        foreach (var log in Directory.EnumerateFiles(logDir, "app-*.log").OrderBy(f => f))
        {
            var stamp = Path.GetFileNameWithoutExtension(log)[4..];
            if (string.CompareOrdinal(stamp, since) < 0 || HistoryLog.ParseStamp(stamp) is not { } start) continue;
            var day = start.Date;
            var last = start.TimeOfDay - TimeSpan.FromMinutes(1);
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            while (reader.ReadLine() is { } l)
            {
                var m = line.Match(l);
                if (!m.Success) continue;
                var tod = TimeSpan.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (tod < last - TimeSpan.FromHours(1)) day = day.AddDays(1);
                last = tod;
                var id = long.Parse(m.Groups[2].Value);
                if (recordings.Find(start, "接收", id, day + tod) is not { } wav) continue;
                all.Add(new Case($"{stamp}#{id}", wav, new WaveFileReader(wav).TotalTime.TotalSeconds, "forced", Clean(m.Groups[3].Value), ""));
            }
        }
        Write(outPath, all);
        Console.WriteLine($"第二路起作用且有录音的 {all.Count} 句（合计 {all.Sum(c => c.Seconds):F0} 秒）→ {outPath}");
        return 0;
    }

    /// <summary>我说的话：抽出来让听音频的模型复核当时认得对不对（同音字）。outcome 记 send。</summary>
    public static int SendCases(string logDir, string since, string outPath)
    {
        var recordings = new HistoryLog.RecordingIndex(Path.Combine(logDir, "utterances"));
        var all = new List<Case>();
        foreach (var session in HistoryLog.ListSessions(logDir, 1000).Where(s => string.CompareOrdinal(s.Session, since) >= 0).OrderBy(s => s.Start))
            foreach (var (time, r) in HistoryLog.Load(session.FilePath))
                if (r.Channel == "发送" && r.Outcome == "done" && r.Languages.StartsWith("zh>") && recordings.Find(session.Start, "发送", r.Id, time) is { } wav)
                    all.Add(new Case($"{session.Session}#{r.Id}", wav, r.AudioSeconds, "send", Clean(r.Source), Clean(r.Translation)));
        Write(outPath, all);
        Console.WriteLine($"我说的话 {all.Count} 句（合计 {all.Sum(c => c.Seconds):F0} 秒）→ {outPath}");
        return 0;
    }

    /// <summary>列出三个听音频的模型没有一个和当时识别一致的句子（忽略标点和语气字）。</summary>
    public static int Diff(string casesPath)
    {
        var cache = CacheFor(casesPath);
        static string Norm(string s) => new(s.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) && !"嗯呃啊哦哎呀嘛呢吧喽啦的了".Contains(ch)).ToArray());
        foreach (var c in Read(casesPath))
        {
            var heard = Judges.Select(j => cache.Get($"{c.Key}|{j}") ?? "").ToArray();
            if (heard.Any(h => Norm(h) == Norm(c.Recognized))) continue;
            Console.WriteLine($"{c.Key[9..]} 当时:{c.Recognized}\n     听:{string.Join(" ｜ ", heard.Distinct())}");
        }
        return 0;
    }

    private static void Write(string outPath, List<Case> cases)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllLines(outPath, new[] { "key\twav\tseconds\toutcome\trecognized\ttranslation" }
            .Concat(cases.Select(c => string.Join('\t', c.Key, c.Wav, c.Seconds.ToString("F2"), c.Outcome, c.Recognized, c.Translation))), new UTF8Encoding(true));
    }

    private static List<Case> Read(string path) => File.ReadAllLines(path).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 6)
        .Select(c => new Case(c[0], c[1], double.Parse(c[2]), c[3], c[4], c[5])).ToList();

    // ---------- 缓存 ----------

    private sealed class Cache
    {
        private readonly string _path;
        private readonly ConcurrentDictionary<string, string> _map;
        private readonly object _saveLock = new();
        private int _unsaved;

        public Cache(string path)
        {
            _path = path;
            _map = File.Exists(path) ? new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!) : new();
        }

        public string? Get(string key) => _map.GetValueOrDefault(key);

        public void Set(string key, string value)
        {
            _map[key] = value;
            if (Interlocked.Increment(ref _unsaved) % 50 == 0) Save();
        }

        public void Save()
        {
            lock (_saveLock)
                File.WriteAllText(_path, JsonSerializer.Serialize(_map.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value),
                    new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
    }

    private static Cache CacheFor(string casesPath) => new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(casesPath))!, "results.json"));

    // ---------- 识别 ----------

    public static async Task<int> RunAsync(AppConfig cfg, Glossary glossary, string key, string casesPath, string only)
    {
        var cases = Read(casesPath);
        var cache = CacheFor(casesPath);
        var send = cases.Count > 0 && cases[0].Outcome == "send";
        var hot = glossary.HotwordsFor(send ? Direction.ZhToEn : Direction.EnToZh);
        var scene = glossary.AsrScenePromptFor(Direction.EnToZh);
        Console.WriteLine($"{cases.Count} 段，热词 {hot.Count} 个");
        var sendName = "fun-zh@" + Hash(string.Join('|', hot.Keys.Order(StringComparer.Ordinal)))[..6];
        var candidates = send
            ? only == "asr" ? new[] { new Candidate(sendName, "fun-asr-realtime", "zh", false, true) } : []
            : Candidates.Where(c => only.Length == 0 || only.Split(',').Contains(c.Name)).ToArray();
        string? vocab = null;
        if (candidates.Any(c => c.Vocabulary))
            vocab = await AsrVocabulary.CreateAsync(cfg.DashScope, key, "fun-asr-realtime", hot, send ? "zh" : "en");
        if (send && only == "asr") Console.WriteLine($"本次列名 {sendName}");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var jobs = new List<Task>();
        int failed = 0;
        var asrGate = new SemaphoreSlim(6);
        foreach (var candidate in candidates)
            foreach (var c in cases.Where(c => cache.Get($"{c.Key}|{candidate.Name}") == null))
                jobs.Add(Run(asrGate, $"{c.Key}|{candidate.Name}", () => RecognizeAsync(cfg.DashScope, key, c.Wav, candidate, hot, vocab, scene)));
        foreach (var judge in Judges.Where(j => only.Length == 0 || only.Split(',').Contains(j)))
        {
            var gate = new SemaphoreSlim(3); // 听音频的模型限流紧，每个单独限并发
            foreach (var c in cases.Where(c => cache.Get($"{c.Key}|{judge}") == null))
                jobs.Add(Run(gate, $"{c.Key}|{judge}", () => ListenAsync(http, cfg, key, judge, c.Wav, c.Outcome == "send" ? ListenPromptSend : ListenPrompt)));
        }

        Console.WriteLine($"待跑 {jobs.Count} 个请求");
        var all = Task.WhenAll(jobs);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(30000));
            Console.WriteLine($"  {jobs.Count(j => j.IsCompleted)}/{jobs.Count}（失败 {failed}）");
        }
        cache.Save();
        if (vocab != null) await AsrVocabulary.DeleteAsync(cfg.DashScope, key, vocab);
        Console.WriteLine($"完成，失败 {failed}（重跑本命令只补失败的）");
        return failed == 0 ? 0 : 1;

        async Task Run(SemaphoreSlim gate, string cacheKey, Func<Task<string>> work)
        {
            await gate.WaitAsync();
            try { cache.Set(cacheKey, await Retry(work)); }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref failed) <= 8) Console.WriteLine($"{cacheKey}: {ex.Message.Split('\n')[0]}");
            }
            finally { gate.Release(); }
        }
    }

    private static async Task<T> Retry<T>(Func<Task<T>> work)
    {
        for (int i = 0; ; i++)
        {
            try { return await work(); }
            catch when (i < 5) { await Task.Delay(1500 * (i + 1) * (i + 1)); }
        }
    }

    private static async Task<string> RecognizeAsync(DashScopeConfig dc, string key, string wav, Candidate c, Dictionary<string, int> hot, string? vocab, string scene)
    {
        var samples = HistoryLog.ReadRecording(wav) ?? throw new InvalidOperationException("读不了录音 " + wav);
        var req = new AsrRequest(c.Language, c.Scene ? scene : null) { Model = c.Model, Hotwords = c.Hotwords ? hot.ToDictionary(p => p.Key, _ => c.Weight) : null, VocabularyId = c.Vocabulary ? vocab : null };
        await using var session = DashScopeServices.StartAsr(dc, key, req);
        for (int off = 0; off < samples.Length; off += 1600) session.Push(samples.AsSpan(off, Math.Min(1600, samples.Length - off)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        return Clean(await session.FinishAsync(timeout.Token));
    }

    private const string ListenPromptSend =
        "This is one clip of a Chinese (Mandarin) player talking to a teammate while playing Call of Duty. Transcribe exactly the words you hear in Simplified Chinese (keep English words as English). " +
        "Do not translate, explain, or complete the sentence. If there is no intelligible speech, output [none]. Output the transcript only.";

    private const string ListenPrompt =
        "This is one clip of team voice chat in the video game Call of Duty, mostly English, often noisy and compressed. " +
        "Transcribe exactly the words you hear, in the language spoken. Do not translate, explain, or complete the sentence. " +
        "If there is no intelligible speech, output [none]. Output the transcript only.";

    private static async Task<string> ListenAsync(HttpClient http, AppConfig cfg, string key, string model, string wav, string prompt)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["temperature"] = 0.0,
            ["modalities"] = new[] { "text" },
            ["stream"] = true,
            ["messages"] = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "input_audio", input_audio = new { data = "data:;base64," + Convert.ToBase64String(File.ReadAllBytes(wav)), format = "wav" } },
                        new { type = "text", text = prompt },
                    },
                },
            },
        };
        if (model.StartsWith("qwen3.8")) body["reasoning_effort"] = "none";
        return Clean(await PostAsync(http, cfg, key, body));
    }

    private static async Task<string> PostAsync(HttpClient http, AppConfig cfg, string key, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.DashScope.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");

        var answer = new StringBuilder();
        var chunks = text.StartsWith('{') ? [text] : text.Split('\n').Where(l => l.StartsWith("data:") && !l.Contains("[DONE]")).Select(l => l[5..].Trim()).ToArray();
        foreach (var chunk in chunks)
        {
            using var doc = JsonDocument.Parse(chunk);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
            var c = choices[0];
            var msg = c.TryGetProperty("delta", out var d) ? d : c.GetProperty("message");
            if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) answer.Append(content.GetString());
        }
        return answer.ToString();
    }

    internal static async Task<JsonNode> AskJsonAsync(HttpClient http, AppConfig cfg, string key, string system, string user) => await Retry(async () =>
    {
        var answer = await PostAsync(http, cfg, key, new
        {
            model = Arbiter,
            temperature = 0.0,
            enable_thinking = false,
            response_format = new { type = "json_object" },
            messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } },
        });
        // 评判模型偶尔把同一个键写两遍，JsonObject 读到会抛错：按后写的那个算
        using var doc = JsonDocument.Parse(answer);
        var result = new JsonObject();
        foreach (var p in doc.RootElement.EnumerateObject()) result[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        return (JsonNode)result;
    });

    // ---------- 打分 ----------

    private const string ConsensusPrompt =
        "Three independent listeners transcribed the same short clip of Call of Duty team voice chat. " +
        "Decide whether at least two of them agree on what was said: same words carrying the same meaning. Ignore casing, punctuation, fillers (uh, um), stutters and repetitions. " +
        "If two or more agree, give that transcript. If all three differ in meaning, or two of them say [none], there is no agreement. " +
        "Reply in JSON: {\"agree\": true|false, \"reference\": \"transcript or empty\"}";

    private const string HearingPrompt =
        "You check speech recognition of Call of Duty team voice chat. REFERENCE is what was actually said. " +
        "For each candidate transcript, answer whether a teammate reading it would get the same message. " +
        "ok = same meaning (differences only in punctuation, casing, fillers, repetitions, spelling variants, number words vs digits, or small function words that do not change the message). " +
        "wrong = any content word missing, added or replaced so that the message changes (names, places, directions, numbers, actions, negation, game terms), or the text is empty. " +
        "Reply in JSON: {\"A\": \"ok\"|\"wrong\", ...} with one entry per candidate.";

    private const string TranslationPrompt =
        "You check an English to Chinese translation of a teammate's line in Call of Duty voice chat. The translation is read aloud to a Chinese player, so colloquial paraphrase and dropping fillers or repetitions is fine. " +
        "wrong = the meaning changed, key information is lost or invented, negation / direction / number / who-does-what is wrong, or game slang is taken literally. " +
        "Judge only against the English given; do not guess what else might have been said. " +
        "Reply in JSON: {\"verdict\": \"ok\"|\"wrong\", \"why\": \"short reason in Chinese if wrong\"}";

    public static async Task<int> ScoreAsync(AppConfig cfg, string key, string casesPath)
    {
        var cases = Read(casesPath);
        var cache = CacheFor(casesPath);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gate = new SemaphoreSlim(6);
        var names = new[] { "当时" }.Concat(Candidates.Select(c => c.Name)).ToArray();

        var rows = await Task.WhenAll(cases.Select(async c =>
        {
            await gate.WaitAsync();
            try
            {
                var heard = Judges.Select(j => cache.Get($"{c.Key}|{j}") ?? "[none]").ToArray();
                var consensus = await Cached($"{c.Key}|reference", ConsensusPrompt, $"1: {heard[0]}\n2: {heard[1]}\n3: {heard[2]}");
                var agreed = consensus["agree"]?.GetValue<bool>() == true;
                var reference = consensus["reference"]?.GetValue<string>() ?? "";
                if (!agreed || reference.Length == 0 || reference.Contains("[none]"))
                    return (Case: c, Reference: "", Heard: new Dictionary<string, bool>(), Verdict: "uncertain", Why: string.Join(" / ", heard));

                // 打乱顺序、只给字母，免得按模型名偏心
                var texts = names.ToDictionary(n => n, n => n == "当时" ? c.Recognized : cache.Get($"{c.Key}|{n}") ?? "");
                var order = texts.Values.Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();
                var letters = order.Select((t, i) => $"{(char)('A' + i)}: {t}");
                var marks = await Cached($"{c.Key}|hearing|{Hash(reference + string.Join('|', order))}", HearingPrompt, $"REFERENCE: {reference}\n{string.Join('\n', letters)}");
                var ok = texts.ToDictionary(p => p.Key, p => marks[((char)('A' + order.IndexOf(p.Value))).ToString()]?.GetValue<string>() == "ok");

                var verdict = !ok["当时"] ? "misheard" : "correct";
                var why = "";
                if (ok["当时"] && c.Outcome == "done")
                {
                    var t = await Cached($"{c.Key}|translation", TranslationPrompt, $"English: {c.Recognized}\nChinese: {c.Translation}");
                    if (t["verdict"]?.GetValue<string>() == "wrong") (verdict, why) = ("mistranslated", t["why"]?.GetValue<string>() ?? "");
                }
                // 听对了却当成听不清丢掉：队友没听到，也算听这一步的问题
                else if (ok["当时"] && c.Outcome == "garbled") verdict = "dropped";
                return (Case: c, Reference: reference, Heard: ok, Verdict: verdict, Why: why);
            }
            finally { gate.Release(); }
        }));
        cache.Save();

        var dir = Path.GetDirectoryName(Path.GetFullPath(casesPath))!;
        File.WriteAllLines(Path.Combine(dir, "scored.tsv"), new[] { "key\tverdict\treference\trecognized\ttranslation\twhy\t" + string.Join('\t', names) }
            .Concat(rows.Select(r => string.Join('\t', new[] { r.Case.Key, r.Verdict, Clean(r.Reference), r.Case.Recognized, r.Case.Translation, Clean(r.Why) }
                .Concat(names.Select(n => r.Heard.TryGetValue(n, out var v) ? v ? "ok" : "wrong" : ""))))), new UTF8Encoding(true));

        var sure = rows.Where(r => r.Verdict != "uncertain").ToList();
        Console.WriteLine($"\n共 {rows.Length} 句；三个模型能对上的 {sure.Count} 句，对不上（不计）{rows.Length - sure.Count} 句");
        foreach (var (v, label) in new[] { ("correct", "听对也翻对"), ("misheard", "听错"), ("mistranslated", "听对但翻错"), ("dropped", "听对但当成听不清丢掉") })
        {
            var n = sure.Count(r => r.Verdict == v);
            Console.WriteLine($"  {label}：{n}（{100.0 * n / sure.Count:F1}%）");
        }
        Console.WriteLine("\n各识别方案听错的句数（同一批能对上的句子）：");
        foreach (var n in names)
        {
            var wrong = sure.Count(r => !r.Heard[n]);
            var fixedUp = sure.Count(r => !r.Heard["当时"] && r.Heard[n]);
            var broke = sure.Count(r => r.Heard["当时"] && !r.Heard[n]);
            Console.WriteLine($"  {n,-12} 听错 {wrong}（{100.0 * wrong / sure.Count:F1}%）  比当时：纠正 {fixedUp}，弄坏 {broke}");
        }
        return 0;

        async Task<JsonNode> Cached(string cacheKey, string system, string user)
        {
            if (cache.Get(cacheKey) is { } hit) return JsonNode.Parse(hit)!;
            var node = await AskJsonAsync(http, cfg, key, system, user);
            cache.Set(cacheKey, node.ToJsonString());
            return node;
        }
    }

    // ---------- 翻译前后对比 ----------

    private const string SendTranslationPrompt =
        "You check a Chinese to English translation of what a player said to a teammate in Call of Duty voice chat. " +
        "HEARD is what listeners actually heard in the audio; it may include the sentences said just before. SEGMENT is the machine recognition of one segment and may contain same-sounding word mistakes. " +
        "Judge whether ENGLISH conveys what was really said in the part of HEARD that corresponds to SEGMENT. Colloquial paraphrase and dropping fillers or repetitions is fine. " +
        "wrong = the meaning changed, key information is lost or invented, or an English-speaking teammate would not understand it. " +
        "Reply in JSON: {\"verdict\": \"ok\"|\"wrong\", \"why\": \"short reason in Chinese if wrong\"}";

    /// <summary>
    /// 用当前的提示词把识别文字重新翻一遍并打分，改提示词前后各跑一次（label 区分）。
    /// 队友那组只翻 scored.tsv 里听对了的句子；我说的话（cases.tsv，outcome=send）以听音频模型的一致结果为准。
    /// </summary>
    public static async Task<int> TranslateAsync(AppConfig cfg, Glossary glossary, string key, string path, string label)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var send = !Path.GetFileName(path).StartsWith("scored");
        var cache = CacheFor(path);
        var translator = new QwenTranslator(cfg.DashScope, key, glossary);
        var rows = new List<(string Key, string Text, string Truth, List<string> Context)>();
        if (send)
        {
            var cases = Read(path);
            for (int i = 0; i < cases.Count; i++)
            {
                var session = cases[i].Key.Split('#')[0];
                var context = cases.Take(i).Where(c => c.Key.StartsWith(session + "#")).TakeLast(4).Select(c => c.Recognized).ToList();
                rows.Add((cases[i].Key, cases[i].Recognized, string.Join(" / ", Judges.Select(j => cache.Get($"{cases[i].Key}|{j}") ?? "[none]").Distinct()), context));
            }
        }
        else
            rows = File.ReadAllLines(path).Skip(1).Select(l => l.Split('\t')).Where(c => c[1] is "correct" or "mistranslated")
                .Select(c => (c[0], c[3], c[3], new List<string>())).ToList();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gate = new SemaphoreSlim(6);
        var direction = send ? Direction.ZhToEn : Direction.EnToZh;
        var done = await Task.WhenAll(rows.Select(async r =>
        {
            await gate.WaitAsync();
            try
            {
                var translated = Clean((await Retry(() => translator.TranslateAsync(r.Text, direction, r.Context, CancellationToken.None))).Text);
                var cacheKey = $"{r.Key}|tj|{Hash(r.Text + "|" + translated)}";
                var node = cache.Get(cacheKey) is { } hit ? JsonNode.Parse(hit)!
                    : await AskJsonAsync(http, cfg, key, send ? SendTranslationPrompt : TranslationPrompt,
                        send ? $"HEARD: {r.Truth}\nSEGMENT: {r.Text}\nENGLISH: {translated}" : $"English: {r.Text}\nChinese: {translated}");
                cache.Set(cacheKey, node.ToJsonString());
                var ok = node["verdict"]?.GetValue<string>() != "wrong";
                return (r.Key, r.Text, Translated: translated, Ok: ok, Why: ok ? "" : Clean(node["why"]?.GetValue<string>() ?? ""));
            }
            finally { gate.Release(); }
        }));
        cache.Save();
        var outPath = Path.Combine(dir, $"translate-{label}.tsv");
        File.WriteAllLines(outPath, done.Select(d => string.Join('\t', d.Key, d.Ok ? "ok" : "wrong", d.Text, d.Translated, d.Why)), new UTF8Encoding(true));
        Console.WriteLine($"{done.Length} 句，翻错 {done.Count(d => !d.Ok)}（{100.0 * done.Count(d => !d.Ok) / Math.Max(1, done.Length):F1}%）→ {outPath}");
        return 0;
    }

    // ---------- 从记录里找“常被听错写法” ----------

    private const string MinePrompt =
        "These are speech-recognition transcripts of teammates' English voice chat in Call of Duty: Modern Warfare 4 (DMZ). " +
        "Below is the game vocabulary. Find words or phrases in the transcripts that are clearly the recognizer's wrong spelling of a vocabulary term " +
        "(sounds alike, and the sentence only makes sense with the term). Ignore plurals, casing and correct synonyms. Do not report ordinary words that make sense as written. " +
        "Reply in JSON: {\"items\": [{\"heard\": \"wrong words exactly as written\", \"term\": \"vocabulary term\", \"lines\": [line numbers]}]}";

    /// <summary>让大模型在全部记录里找疑似听错的游戏词，再让三个听音频的模型听原录音核实。只打印结果，收不收进术语包由人定。</summary>
    public static async Task<int> MineAsync(AppConfig cfg, Glossary glossary, string key, string casesPath)
    {
        var cases = Read(casesPath);
        var cache = CacheFor(casesPath);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        var vocabulary = string.Join("; ", glossary.TermsFor(Direction.EnToZh).Select(t => t.Source).Distinct(StringComparer.OrdinalIgnoreCase));
        var found = new Dictionary<(string Heard, string Term), HashSet<int>>();
        var gate = new SemaphoreSlim(4);
        var answers = await Task.WhenAll(cases.Select((c, i) => $"{i}: {c.Recognized}").Chunk(200).Select(async (chunk, n) =>
        {
            await gate.WaitAsync();
            try
            {
                var cacheKey = $"mine|{n}|{Hash(string.Join('\n', chunk) + vocabulary)}";
                if (cache.Get(cacheKey) is { } hit) return JsonNode.Parse(hit)!;
                var node = await AskJsonAsync(http, cfg, key, MinePrompt + "\nVocabulary: " + vocabulary, string.Join('\n', chunk));
                cache.Set(cacheKey, node.ToJsonString());
                return node;
            }
            finally { gate.Release(); }
        }));
        cache.Save();
        foreach (var item in answers.SelectMany(a => a["items"]?.AsArray().Where(x => x != null) ?? []))
        {
            var heard = item!["heard"]?.GetValue<string>().Trim().ToLowerInvariant() ?? "";
            var term = item["term"]?.GetValue<string>().Trim() ?? "";
            if (heard.Length == 0 || heard.Equals(term, StringComparison.OrdinalIgnoreCase)) continue;
            // 模型给的行号不可靠，按文字自己找
            var lines = Enumerable.Range(0, cases.Count).Where(i => Regex.IsMatch(cases[i].Recognized, @"\b" + Regex.Escape(heard) + @"\b", RegexOptions.IgnoreCase));
            if (!found.TryGetValue((heard, term), out var set)) found[(heard, term)] = set = new();
            set.UnionWith(lines);
        }
        var repeated = found.Where(p => p.Value.Count >= 2).OrderByDescending(p => p.Value.Count).ToList();
        Console.WriteLine($"{cases.Count} 句里出现两次以上的疑似写法 {repeated.Count} 种，听录音核实");

        var listen = new SemaphoreSlim(4);
        await Task.WhenAll(repeated.SelectMany(p => p.Value.Take(5)).Distinct().SelectMany(i => Judges.Select(async judge =>
        {
            var cacheKey = $"{cases[i].Key}|{judge}";
            if (cache.Get(cacheKey) != null) return;
            await listen.WaitAsync();
            try { cache.Set(cacheKey, await Retry(() => ListenAsync(http, cfg, key, judge, cases[i].Wav, ListenPrompt))); }
            catch (Exception ex) { Console.WriteLine($"{cacheKey}: {ex.Message.Split('\n')[0]}"); }
            finally { listen.Release(); }
        })));
        cache.Save();

        static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        foreach (var ((heard, term), lines) in repeated)
        {
            var checkedLines = lines.Take(5).ToList();
            var confirmed = checkedLines.Count(i => Judges.Count(j => Norm(cache.Get($"{cases[i].Key}|{j}") ?? "").Contains(Norm(term).TrimEnd('s'))) >= 2);
            Console.WriteLine($"  {heard} → {term}：出现 {lines.Count}，听了 {checkedLines.Count}，证实 {confirmed}｜{cases[checkedLines[0]].Recognized}");
        }
        return 0;
    }

    private static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..12];

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();
}
