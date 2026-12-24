using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;
using GVT.Core.Speakers;
using NAudio.Wave;

/// <summary>
/// 队友说的是中文还是英文：用真实对局的记录对比几种判断办法（docs/research/receive-language.md）。
///   lang-cases [logs 目录] --out rows.tsv          把历史记录、日志里的两种读法、录音和声纹标签对到一起
///   lang-eval rows.tsv --kind text|audio --model m  对需要二选一的句子跑一种办法（结果按编号缓存，重跑不重复花钱）
/// 输出里有队友说话内容，只放在 samples/（不进 git）。
/// </summary>
static class LangCompare
{
    public const int Columns = 10; // key, session, id, speaker, outcome, source, lang, zh, en, wav

    public static int Cases(AppConfig cfg, string logDir, string outPath)
    {
        // 日志里的二选一记录
        var disputed = new List<(DateTime At, long Id, string Lang, string Zh, string En, bool Used)>();
        var line = new Regex(@"^(\d\d:\d\d:\d\d\.\d{3}) \[INFO\] 接收#(\d+) 语种 (\S+?)：(.*) / 英文读法：(.*) → (\S+)$");
        foreach (var log in Directory.EnumerateFiles(logDir, "app-*.log").OrderBy(f => f))
        {
            if (HistoryLog.ParseStamp(Path.GetFileNameWithoutExtension(log)[4..]) is not { } start) continue;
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
                disputed.Add((day + tod, long.Parse(m.Groups[2].Value), m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value, false));
            }
        }

        var recordings = new HistoryLog.RecordingIndex(Path.Combine(logDir, "utterances"));
        var model = Path.GetFullPath(cfg.Receive.SpeakerModelPath);
        var sb = new StringBuilder("key\tsession\tid\tspeaker\toutcome\tsource\tlang\tzh\ten\twav\n");
        var byId = disputed.Select((d, i) => (d, i)).ToLookup(x => x.d.Id, x => x.i);
        var used = new bool[disputed.Count];
        int matched = 0, total = 0;
        foreach (var session in HistoryLog.ListSessions(logDir, 1000).OrderBy(s => s.Start))
        {
            var rows = HistoryLog.Load(session.FilePath).Where(r => r.Record.Channel == "接收").OrderBy(r => r.Time).ToList();
            var cases = new (int Index, string? Wav)[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                var (time, r) = rows[i];
                int best = -1;
                foreach (var j in byId[r.Id])
                {
                    var gap = (time - disputed[j].At).TotalSeconds;
                    if (!used[j] && gap is > -2 and < 90 && (best < 0 || disputed[j].At > disputed[best].At)) best = j;
                }
                if (best >= 0) used[best] = true;
                cases[i] = (best, recordings.Find(session.Start, "接收", r.Id, time));
            }
            if (!cases.Any(c => c.Index >= 0)) continue; // 这一局没有需要二选一的句子

            // 和正式运行时一样：按先后顺序在线聚类
            using var tracker = new SpeakerTracker(model, cfg.Receive.SpeakerThreshold);
            for (int i = 0; i < rows.Count; i++)
            {
                var (time, r) = rows[i];
                var (d, wav) = cases[i];
                var speaker = wav == null ? null : tracker.Identify(r.Id, Load(wav));
                total++;
                if (d >= 0) matched++;
                var c = d >= 0 ? disputed[d] : default;
                sb.Append(string.Join('\t', $"{session.Session}#{r.Id}", session.Session, r.Id, speaker ?? "", r.Outcome, Clean(r.Source),
                    d >= 0 ? c.Lang : "", d >= 0 ? Clean(c.Zh) : "", d >= 0 ? Clean(c.En) : "", wav ?? "")).Append('\n');
            }
            Console.WriteLine($"{session.Session}：{rows.Count} 句，二选一 {cases.Count(c => c.Index >= 0)} 句，有录音 {cases.Count(c => c.Wav != null)} 句，队友 {tracker.Clusterer.Speakers.Count} 个");
        }
        // 历史和录音已经被清理掉的那些局：只有两种读法，仍可用来检验文字判断
        for (int j = 0; j < disputed.Count; j++)
            if (!used[j])
            {
                var c = disputed[j];
                sb.Append(string.Join('\t', $"log-{c.At:yyyyMMdd-HHmmss}#{c.Id}", $"log-{c.At:yyyyMMdd}", c.Id, "", "", "", c.Lang, Clean(c.Zh), Clean(c.En), "")).Append('\n');
            }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
        Console.WriteLine($"共 {total} 句，二选一对上 {matched}/{disputed.Count} → {outPath}");
        return 0;
    }

    /// <summary>
    /// 按时间顺序重放每一局，比较几种判断规则。labels：key\tZ|E|?（标准答案：说的是中文 / 英文 / 拿不准），
    /// 没写的行：昨晚那局按声纹（A=说中文的队友，B=说英文的队友），其余只看中间读法是否成句。
    /// answers：名字=结果文件（lang-eval 的输出）。
    /// </summary>
    public static int Score(string rowsPath, string labelsPath, IReadOnlyList<(string Name, string Path)> answers, bool verbose)
    {
        var labels = File.ReadAllLines(labelsPath).Select(l => l.Split('\t')).Where(c => c.Length >= 2 && !c[0].StartsWith('#'))
            .ToDictionary(c => c[0].Trim(), c => c[1].Trim()[0]);
        var rows = ReadRows(rowsPath).Where(c => !c[0].StartsWith("log-")).ToList();
        var verdicts = answers.Select(a => (a.Name, En: File.ReadAllLines(a.Path).Select(l => l.Split('\t')).Where(c => c.Length > 1)
            .ToDictionary(c => c[0], c => c[1].Contains("\"en\"")))).ToList();

        static int Words(string s) => Regex.Matches(s, @"[A-Za-z']+").Count;
        static bool Announced(string s) => !TranslationChannel.IsNoise(s) && !TranslationChannel.IsBackchannel(s) && !TranslationChannel.IsDanglingFragment(s);

        var decisions = new List<string>(); // --verbose 时另存一份逐句结果，便于比较两种规则改变了哪些句子
        Console.WriteLine("规则\t中文当成英文(其中会播报)\t英文当成中文(其中本该播报)\t拿不准的判英/判中");
        foreach (var (name, judge) in verdicts)
            foreach (var (tag, cjkRule, prior, judgeShort) in new[]
            {
                ("", false, 0, false),
                ("+读法含汉字", true, 0, false),
                ("+按队友记语言", false, 1, false),
                ("+汉字+记语言", true, 1, false),
                ("+汉字+只记中文", true, 2, false),
                ("+汉字+只记中文+短句也问", true, 2, true),
                ("+汉字+记语言+短句也问", true, 1, true),
            })
            {
                int falseEn = 0, falseEnSaid = 0, falseZh = 0, falseZhSaid = 0, unsureEn = 0, unsureZh = 0;
                var wrong = new List<string>();
                foreach (var session in rows.GroupBy(c => c[1]))
                {
                    var heard = new Dictionary<string, (int Zh, int En)>();
                    foreach (var c in session)
                    {
                        string speaker = c[3], lang = c[6], zh = c[7], en = c[8];
                        if (lang.Length == 0 || lang == "en")
                        {
                            if (speaker.Length > 0 && Words(c[5]) >= 3) { var h = heard.GetValueOrDefault(speaker); heard[speaker] = (h.Zh, h.En + 1); }
                            continue;
                        }
                        var known = heard.GetValueOrDefault(speaker);
                        bool? usual = speaker.Length == 0 ? null
                            : known.Zh >= 2 && known.Zh >= 2 * known.En ? false
                            : known.En >= 2 && known.En >= 2 * known.Zh ? true : null;
                        bool hasCjk = en.Any(TextUtil.IsCjk);
                        bool isEn;
                        if (en.Length == 0 || TranslationChannel.IsNoise(en)) isEn = false;
                        else if (cjkRule && hasCjk) isEn = false;
                        else if (TranslationChannel.IsOtherLanguage(lang)) isEn = true;
                        else if (prior > 0 && usual is { } u && (prior == 1 || !u)) isEn = u;
                        else if (!judgeShort && TranslationChannel.MeaningfulCjk(zh) <= 2 && !zh.Any(char.IsAsciiLetter)) isEn = true;
                        else isEn = judge.TryGetValue(c[0], out var v) && v;

                        if (verbose) decisions.Add($"{name}{tag}\t{c[0]}\t{(isEn ? 'E' : 'Z')}\t{speaker}\t{zh}\t{en}");

                        // 只用可靠的句子记语言：成句的中文判成中文才算一次中文（英文只认自动识别出的整句英文）
                        if (!isEn && speaker.Length > 0 && TranslationChannel.MeaningfulCjk(zh) >= 5 && lang is "zh" or "yue")
                            heard[speaker] = (known.Zh + 1, known.En);

                        var label = labels.TryGetValue(c[0], out var l) ? l
                            : c[1] == "20261223-205731" && speaker == "A" ? 'Z'
                            : c[1] == "20261223-205731" && speaker == "B" ? 'E' : 'X';
                        if (label == 'Z' && isEn && !TranslationChannel.IsNoise(zh)) { falseEn++; if (Announced(en)) falseEnSaid++; wrong.Add($"中→英 {c[0]} [{speaker}] {zh} || {en}"); }
                        else if (label == 'E' && !isEn && !TranslationChannel.IsNoise(en)) { falseZh++; if (Announced(en)) falseZhSaid++; wrong.Add($"英→中 {c[0]} [{speaker}] {zh} || {en}"); }
                        else if (label == '?') { if (isEn) unsureEn++; else unsureZh++; }
                    }
                }
                Console.WriteLine($"{name}{tag}\t{falseEn}({falseEnSaid})\t{falseZh}({falseZhSaid})\t{unsureEn}/{unsureZh}");
                if (verbose) foreach (var w in wrong) Console.WriteLine("    " + w);
            }
        if (verbose) File.WriteAllLines(Path.ChangeExtension(labelsPath, ".decisions.tsv"), decisions);
        return 0;
    }

    public static List<string[]> ReadRows(string path)
        => File.ReadAllLines(path).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= Columns).ToList();

    /// <summary>
    /// kind = text：把两种读法发给文字模型（system = prompt 文件）；kind = audio：把录音发给能听声音的模型。
    /// 结果追加写进 out（key\t回答\t毫秒\t输入token），已经有的不再请求。
    /// </summary>
    public static async Task<int> EvalAsync(AppConfig cfg, string key, string rowsPath, string outPath, string kind, string model,
        string promptFile, string? keysFile, int parallel)
    {
        // --prompt app = 程序里正在用的判断说明
        var prompt = promptFile == "app"
            ? new QwenTranslator(cfg.DashScope, key, TermStore.LoadActive(cfg)).LanguageJudgePrompt
            : File.ReadAllText(promptFile).Trim();
        var only = keysFile == null ? null : File.ReadAllLines(keysFile).Select(l => l.Split('\t')[0].Trim()).Where(l => l.Length > 0).ToHashSet();
        var rows = ReadRows(rowsPath).Where(c => c[6].Length > 0 && c[6] != "en" && c[8].Length > 0 && (only == null || only.Contains(c[0]))).ToList();
        if (kind == "audio") rows = rows.Where(c => c[9].Length > 0 && File.Exists(c[9])).ToList();
        var done = File.Exists(outPath) ? File.ReadAllLines(outPath).Select(l => l.Split('\t')[0]).ToHashSet() : new HashSet<string>();
        var todo = rows.Where(c => !done.Contains(c[0])).ToList();
        Console.WriteLine($"{rows.Count} 句，要请求 {todo.Count} 句（{model}）");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var sem = new SemaphoreSlim(parallel);
        var results = new ConcurrentQueue<string>();
        int n = 0, failed = 0;
        long inTokens = 0, outTokens = 0, audioTokens = 0;
        var gate = new object();
        await Task.WhenAll(todo.Select(async c =>
        {
            await sem.WaitAsync();
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        object body = kind == "audio" ? AudioBody(model, prompt, c[9]) : TextBody(model, prompt, c[7], c[8]);
                        var sw = Stopwatch.StartNew();
                        var (answer, i, o, a) = await ChatAsync(http, cfg, key, body);
                        Interlocked.Add(ref inTokens, i);
                        Interlocked.Add(ref outTokens, o);
                        Interlocked.Add(ref audioTokens, a);
                        lock (gate) File.AppendAllText(outPath, $"{c[0]}\t{Clean(answer)}\t{sw.ElapsedMilliseconds}\t{i}\n");
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (attempt < 2) { await Task.Delay(1000 * (attempt + 1)); continue; }
                        if (Interlocked.Increment(ref failed) <= 5) Console.WriteLine($"{c[0]}: {ex.Message}");
                        break;
                    }
                }
                if (Interlocked.Increment(ref n) % 100 == 0) Console.WriteLine($"{n}/{todo.Count}");
            }
            finally { sem.Release(); }
        }));
        Console.WriteLine($"完成 {n - failed}，失败 {failed}；输入 {inTokens} token（其中音频 {audioTokens}），输出 {outTokens} token → {outPath}");
        return 0;
    }

    private static object TextBody(string model, string system, string zh, string en) => new
    {
        model,
        temperature = 0.0,
        enable_thinking = false,
        response_format = new { type = "json_object" },
        messages = new object[]
        {
            new { role = "system", content = system },
            new { role = "user", content = $"Chinese transcription: {zh}\nEnglish transcription: {en}" },
        },
    };

    private static object AudioBody(string model, string system, string wav)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["temperature"] = 0.0,
            ["modalities"] = new[] { "text" },
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true },
            ["messages"] = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "input_audio", input_audio = new { data = "data:;base64," + Convert.ToBase64String(File.ReadAllBytes(wav)), format = "wav" } },
                        new { type = "text", text = system },
                    },
                },
            },
        };
        if (model.StartsWith("qwen3.8")) body["reasoning_effort"] = "none";
        return body;
    }

    private static async Task<(string Answer, long In, long Out, long Audio)> ChatAsync(HttpClient http, AppConfig cfg, string key, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.DashScope.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");

        var answer = new StringBuilder();
        long i = 0, o = 0, a = 0;
        var chunks = text.StartsWith('{') ? new[] { text } : text.Split('\n').Where(l => l.StartsWith("data:") && !l.Contains("[DONE]")).Select(l => l[5..].Trim()).ToArray();
        foreach (var chunk in chunks)
        {
            using var doc = JsonDocument.Parse(chunk);
            var root = doc.RootElement;
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var c = choices[0];
                var msg = c.TryGetProperty("delta", out var d) ? d : c.GetProperty("message");
                if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) answer.Append(content.GetString());
            }
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("prompt_tokens", out var pt)) i = pt.GetInt64();
                if (u.TryGetProperty("completion_tokens", out var ct)) o = ct.GetInt64();
                if (u.TryGetProperty("prompt_tokens_details", out var det) && det.ValueKind == JsonValueKind.Object && det.TryGetProperty("audio_tokens", out var at)) a = at.GetInt64();
            }
        }
        return (answer.ToString(), i, o, a);
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();

    private static float[] Load(string wav)
    {
        using var r = new WaveFileReader(wav);
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        return PcmConvert.Pcm16ToFloat(bytes.AsSpan(0, n));
    }
}
