using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Pipeline;

namespace GVT.Core.Feedback;

/// <summary>复盘里的一段录音。</summary>
/// <param name="Recognized">当时实时识别出来的文字。</param>
public sealed record ReviewClip(string Session, string Channel, long Id, DateTime Time, string Recognized, string Translation,
    string Outcome, string AudioPath, double Seconds)
{
    public bool IsMe => Channel == "发送";
    public string FileName => Path.GetFileName(AudioPath);
}

/// <summary>挑出来请用户听的一句。</summary>
public sealed record ReviewCandidate(ReviewClip Clip, string Offline, double Score, bool Marked);

/// <summary>反复听错的词。</summary>
public sealed record ReviewWord(string Word, int Count, IReadOnlyList<string> HeardAs);

/// <summary>
/// 赛后复盘：用更准的离线识别把录音重听一遍，和当时实时识别的结果对比，挑出最可能听错的几句请用户判定。
/// 这里只做挑选和比较，不依赖界面；调识别接口由调用方给。
/// </summary>
public static class SessionReview
{
    public const string Model = "qwen3-asr-flash";
    /// <summary>两次识别差这么多（按词）才算可疑。</summary>
    private const double SuspiciousFrom = 0.2;

    // ---------- 找录音 ----------

    /// <summary>一局里带录音的句子。fallbackAudio：没开“保存识别音频”时，游戏里标过的句子另存在反馈文件夹。</summary>
    public static List<ReviewClip> FromSession(IReadOnlyList<HistoryRow> rows, DateTime sessionStart, string session,
        HistoryLog.RecordingIndex recordings, Func<string, long, string?>? fallbackAudio = null)
    {
        var clips = new List<ReviewClip>();
        foreach (var (time, r) in rows.Where(r => r.Record.Outcome != "raw")) // 原声是我自己说的话，复盘不用听
        {
            var path = recordings.Find(sessionStart, r.Channel, r.Id, time) ?? fallbackAudio?.Invoke(r.Channel, r.Id);
            if (path == null || !File.Exists(path)) continue;
            var text = string.IsNullOrWhiteSpace(r.Source) ? ReadText(path) : r.Source;
            clips.Add(new ReviewClip(session, r.Channel, r.Id, time, text, r.Translation, r.Outcome, path, Duration(path)));
        }
        return clips;
    }

    /// <summary>随机抽几段队友的历史录音（跳过听过的、太短太长的、纯语气词和不是队友主要语言的）。</summary>
    public static List<ReviewClip> Sample(string logDir, int count, Random random, IReadOnlySet<string> skipFiles, string mate = Lang.En)
    {
        var rules = Lang.Get(mate).Rules;
        var dir = Path.Combine(logDir, "utterances");
        if (!Directory.Exists(dir)) return new();
        var sessions = Directory.EnumerateFiles(logDir, "latency-*.csv")
            .Select(f => HistoryLog.ParseStamp(Path.GetFileNameWithoutExtension(f)["latency-".Length..]))
            .Where(t => t != null).Select(t => t!.Value).OrderBy(t => t).ToList();

        var files = Directory.EnumerateFiles(dir, "*-recv-*.wav").ToArray();
        random.Shuffle(files);
        var clips = new List<ReviewClip>();
        foreach (var f in files)
        {
            if (clips.Count >= count) break;
            if (skipFiles.Contains(Path.GetFileName(f))) continue;
            var parts = Path.GetFileNameWithoutExtension(f).Split('-');
            if (parts.Length != 4 || !long.TryParse(parts[3], out var id) || HistoryLog.ParseStamp(parts[0] + "-" + parts[1]) is not { } at) continue;
            var seconds = Duration(f);
            if (seconds is < 0.8 or > 15) continue;
            var text = ReadText(f);
            if (!InLanguage(text, mate) || TranslationChannel.IsNoise(text) || rules.IsBackchannel(text, null)) continue;
            // 算到它所在的那一局（反馈和历史记录对得上）
            var start = sessions.LastOrDefault(t => t <= at);
            var session = (start == default ? at : start).ToString("yyyyMMdd-HHmmss");
            clips.Add(new ReviewClip(session, "接收", id, at, text, "", "", f, seconds));
        }
        return clips.OrderBy(c => c.Time).ToList();
    }

    private static string ReadText(string wavPath)
    {
        var txt = Path.ChangeExtension(wavPath, ".txt");
        try { return File.Exists(txt) ? File.ReadAllText(txt).Trim() : ""; }
        catch (IOException) { return ""; }
    }

    /// <summary>录音时长（16 kHz 单声道 16 位，按文件大小算，文件头几十字节忽略）。</summary>
    public static double Duration(string wavPath)
    {
        try { return Math.Max(0, new FileInfo(wavPath).Length - 46) / 32000.0; }
        catch (IOException) { return 0; }
    }

    // ---------- 离线识别 ----------

    public static double EstimateYuan(IEnumerable<ReviewClip> clips, string model = Model)
    {
        var seconds = clips.Sum(c => c.Seconds);
        var p = Pricing.For(ServiceKind.Asr, model);
        // 按 token 收费的模型实测每秒约 12 个输入、3 个输出 token
        return p.ByTokens ? seconds * (12 * p.PerMInputTokens + 3 * p.PerMOutputTokens) / 1e6 : seconds * p.PerSecond;
    }

    /// <summary>平台对每分钟请求数有限制（qwen3-asr-flash 100 次，qwen-audio 600 次），留一点余量。</summary>
    public static int PerMinute(string model) => model.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase) ? 540 : 90;

    /// <summary>给离线识别的语种提示：队友说的是主要语言时指定它；别的语言或没识别出来的让模型自己判断。</summary>
    public static string? LanguageHint(ReviewClip c, string speak = Lang.Zh, string mate = Lang.En)
        => c.IsMe ? speak : InLanguage(c.Recognized, mate) ? mate : null;

    private static bool InLanguage(string text, string language)
        => language == Lang.En
            ? text.Any(char.IsAsciiLetter) && !LanguageText.HasEastAsian(text)
            : text.Any(char.IsLetter) && LanguageText.Guess(text) == language;

    /// <summary>
    /// 逐段识别（同时几段，每分钟不超过 perMinute 次，被限流时等一会儿再试）。个别失败的跳过；全部失败时抛出第一个错误。
    /// 返回 录音路径 → 文字。
    /// </summary>
    public static async Task<Dictionary<string, string>> RecognizeAsync(IReadOnlyList<ReviewClip> clips,
        Func<ReviewClip, float[], CancellationToken, Task<string>> recognize, IProgress<int>? progress, CancellationToken ct,
        int parallel = 4, int perMinute = 90, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        var results = new Dictionary<string, string>();
        Exception? firstError = null;
        int done = 0, failed = 0;

        // 开头可以连着发一批（额度是按分钟算的），之后匀速
        var interval = TimeSpan.FromSeconds(60.0 / Math.Max(1, perMinute));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var gate = new object();
        var burst = interval * Math.Min(30, perMinute / 3);
        var next = -burst;
        Task PaceAsync(CancellationToken token)
        {
            TimeSpan wait;
            lock (gate)
            {
                var now = clock.Elapsed;
                if (next < now - burst) next = now - burst;
                wait = next - now;
                next += interval;
            }
            return wait > TimeSpan.Zero ? delay(wait, token) : Task.CompletedTask;
        }

        await Parallel.ForEachAsync(clips, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (clip, token) =>
        {
            try
            {
                var audio = HistoryLog.ReadRecording(clip.AudioPath) ?? throw new IOException("录音读不出来：" + clip.FileName);
                for (int attempt = 0; ; attempt++)
                {
                    await PaceAsync(token).ConfigureAwait(false);
                    try
                    {
                        var text = await recognize(clip, audio, token).ConfigureAwait(false);
                        lock (results) results[clip.AudioPath] = text;
                        break;
                    }
                    catch (DashScopeException ex) when (attempt < 4 && ex.Message.Contains(" 429"))
                    {
                        await delay(TimeSpan.FromSeconds(3 << attempt), token).ConfigureAwait(false);
                    }
                    catch (DashScopeException ex) when (ex.Message.Contains("ASR_RESPONSE_HAVE_NO_WORDS"))
                    {
                        // 离线一个词都没听到（多半是一段杂音）：当成空结果参与挑选，不算失败
                        lock (results) results[clip.AudioPath] = "";
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                Interlocked.Increment(ref failed);
                Interlocked.CompareExchange(ref firstError, ex, null);
                Log.Warn($"复盘识别失败（{clip.FileName}）：{ex.Message}");
                // 一直失败（没网、Key 失效）就别把几百段都试一遍
                if (Volatile.Read(ref failed) >= 8 && results.Count == 0) throw;
            }
            progress?.Report(Interlocked.Increment(ref done));
        }).ConfigureAwait(false);
        if (results.Count == 0 && firstError != null) throw firstError;
        return results;
    }

    // ---------- 比较和挑选 ----------

    /// <summary>拆成词：汉字一个一个算，英文和数字按词；大小写、标点不算区别。返回 (用来比较的, 原样)。</summary>
    internal static List<(string Key, string Text)> Tokens(string text)
    {
        var tokens = new List<(string, string)>();
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length == 0) return;
            var raw = word.ToString().Trim('\'');
            word.Clear();
            if (raw.Length == 0) return;
            var key = raw.ToLowerInvariant();
            tokens.Add((Same.TryGetValue(key, out var s) ? s : key, raw));
        }
        foreach (var c in text)
        {
            if (TextUtil.IsUnspaced(c)) { Flush(); tokens.Add((c.ToString(), c.ToString())); }
            else if (char.IsLetterOrDigit(c)) word.Append(c);
            else if (c is '\'' or '’') word.Append('\'');
            else Flush();
        }
        Flush();
        return tokens;
    }

    /// <summary>写法不同、意思一样，不算听得不一样。</summary>
    private static readonly Dictionary<string, string> Same = new(StringComparer.Ordinal)
    {
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6",
        ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10", ["okay"] = "ok", ["alright"] = "ok",
    };

    /// <summary>两段文字差多少（0 = 一样，1 = 完全不同）：按词的编辑距离 ÷ 较长一方的词数。</summary>
    public static double Difference(string a, string b)
    {
        var x = Tokens(a).Select(t => t.Key).ToList();
        var y = Tokens(b).Select(t => t.Key).ToList();
        if (x.Count == 0 && y.Count == 0) return 0;
        if (x.Count == 0 || y.Count == 0) return 1;
        // head shot / headshot 这种只差空格的
        if (string.Concat(x) == string.Concat(y)) return 0;
        var table = Distance(x, y);
        return table[x.Count, y.Count] / (double)Math.Max(x.Count, y.Count);
    }

    private static int[,] Distance(IReadOnlyList<string> x, IReadOnlyList<string> y)
    {
        var d = new int[x.Count + 1, y.Count + 1];
        for (int i = 0; i <= x.Count; i++) d[i, 0] = i;
        for (int j = 0; j <= y.Count; j++) d[0, j] = j;
        for (int i = 1; i <= x.Count; i++)
            for (int j = 1; j <= y.Count; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (x[i - 1] == y[j - 1] ? 0 : 1));
        return d;
    }

    /// <summary>
    /// 挑最可疑的几句：游戏里标过的排最前面（一定列出）；其余按两次识别差别的大小排，一两个词的短句权重低一些；
    /// 实时那边没听清、离线却听出话来的加分。两次一样的不列。
    /// </summary>
    public static List<ReviewCandidate> Pick(IEnumerable<ReviewClip> clips, IReadOnlyDictionary<string, string> offline,
        Func<ReviewClip, bool> marked, int max = 10)
    {
        var list = new List<ReviewCandidate>();
        foreach (var c in clips)
        {
            bool flagged = marked(c);
            var has = offline.TryGetValue(c.AudioPath, out var other);
            double score = 0;
            if (has && !(IsBackchannel(c.Recognized) && IsBackchannel(other!)))
            {
                var diff = Difference(c.Recognized, other!);
                if (diff >= SuspiciousFrom)
                {
                    var words = Math.Max(Tokens(c.Recognized).Count, Tokens(other!).Count);
                    score = diff * (0.5 + 0.5 * Math.Min(1, words / 4.0));
                    // 离线什么都没听出来：多半是一段噪声，排后面
                    if (Tokens(other!).Count == 0) score = Math.Min(score, 0.4);
                    if (c.Outcome is "garbled" or "empty-translation" or "empty" && Tokens(other!).Count > 0) score += 0.5;
                }
            }
            if (flagged) score += 2;
            if (score > 0) list.Add(new ReviewCandidate(c, has ? other! : "", score, flagged));
        }
        int keep = Math.Max(max, Math.Min(list.Count(x => x.Marked), max * 2));
        return list.OrderByDescending(x => x.Score).ThenBy(x => x.Clip.Time).Take(keep).ToList();
    }

    private static bool IsBackchannel(string text) => Lang.Get(LanguageText.Guess(text)).Rules.IsBackchannel(text, null);

    // ---------- 反复听错的词 ----------

    /// <summary>
    /// 从改正过的句子里找反复听错的词：对照“当时识别成什么”和“实际说的是什么”，
    /// 实际说了、当时没识别出来的词，出现在 min 句以上的列出来（已经在术语里的、常见虚词不算）。
    /// </summary>
    public static List<ReviewWord> RecurringWords(IEnumerable<(string Recognized, string Reference)> corrections,
        Func<string, bool> known, int min = 2)
    {
        var found = new Dictionary<string, (string Text, int Count, List<string> HeardAs)>(StringComparer.Ordinal);
        foreach (var (recognized, reference) in corrections.Distinct())
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (word, heard) in Missed(recognized, reference))
            {
                var key = word.ToLowerInvariant();
                if (!seen.Add(key) || Common.Contains(key) || known(word)) continue;
                if (!found.TryGetValue(key, out var e)) e = (word, 0, new List<string>());
                if (heard.Length > 0 && !e.HeardAs.Contains(heard, StringComparer.OrdinalIgnoreCase)) e.HeardAs.Add(heard);
                found[key] = (e.Text, e.Count + 1, e.HeardAs);
            }
        }
        return found.Values.Where(e => e.Count >= min).OrderByDescending(e => e.Count).ThenBy(e => e.Text)
            .Select(e => new ReviewWord(e.Text, e.Count, e.HeardAs)).ToList();
    }

    /// <summary>实际说的话里没被认出来的词，和当时被认成了什么。连着的汉字、假名并成一个词。</summary>
    private static IEnumerable<(string Word, string Heard)> Missed(string recognized, string reference)
    {
        var x = Tokens(recognized);
        var y = Tokens(reference);
        if (x.Count == 0 || y.Count == 0) yield break;
        var d = Distance(x.Select(t => t.Key).ToList(), y.Select(t => t.Key).ToList());

        // 倒着走一遍编辑路径：每个没对上的参考词，记下对着它的识别词
        var pairs = new List<(int Ref, int Rec)>(); // Rec = -1 表示漏听
        int i = x.Count, j = y.Count;
        while (i > 0 || j > 0)
        {
            if (i > 0 && j > 0 && d[i, j] == d[i - 1, j - 1] + (x[i - 1].Key == y[j - 1].Key ? 0 : 1))
            {
                if (x[i - 1].Key != y[j - 1].Key) pairs.Add((j - 1, i - 1));
                i--; j--;
            }
            else if (j > 0 && d[i, j] == d[i, j - 1] + 1) { pairs.Add((j - 1, -1)); j--; }
            else i--;
        }
        pairs.Reverse();

        for (int k = 0; k < pairs.Count; k++)
        {
            var (r, h) = pairs[k];
            var text = y[r].Text;
            if (!TextUtil.IsUnspaced(text[0]))
            {
                // 韩语两个音节就是一个词（저격、엄호）
                if (text.Length >= (LanguageText.IsHangul(text[0]) ? 2 : 3) && !text.All(char.IsDigit)) yield return (text, h >= 0 && !TextUtil.IsUnspaced(x[h].Text[0]) ? x[h].Text : "");
                continue;
            }
            var word = new StringBuilder(text);
            var heard = new StringBuilder(h >= 0 ? x[h].Text : "");
            // 中间隔着一个碰巧相同的字，还算同一个词（奎龙<地>铁站）
            while (k + 1 < pairs.Count && pairs[k + 1].Ref - pairs[k].Ref is 1 or 2
                && Enumerable.Range(pairs[k].Ref + 1, pairs[k + 1].Ref - pairs[k].Ref).All(n => TextUtil.IsUnspaced(y[n].Text[0])))
            {
                for (int n = pairs[k].Ref + 1; n <= pairs[k + 1].Ref; n++) word.Append(y[n].Text);
                k++;
                if (pairs[k].Rec >= 0) heard.Append(x[pairs[k].Rec].Text);
            }
            if (word.Length is >= 2 and <= 6) yield return (word.ToString(), heard.ToString());
        }
    }

    /// <summary>常见的虚词、口头语：不当成生词，也不能当成“错写法”（会把正常的话翻坏）。</summary>
    public static bool IsCommonWord(string word) => Common.Contains(word.ToLowerInvariant());

    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "the", "and", "you", "are", "was", "were", "that", "this", "there", "here", "they", "them", "their", "then", "than",
        "what", "when", "where", "which", "who", "how", "why", "with", "from", "for", "not", "yes", "yeah", "can", "can't",
        "could", "would", "should", "will", "won't", "have", "has", "had", "does", "don't", "did", "didn't", "get", "got",
        "going", "gonna", "want", "wanna", "need", "just", "like", "now", "out", "off", "over", "one", "all", "any", "some",
        "him", "her", "his", "she", "its", "it's", "i'm", "i've", "i'll", "he's", "she's", "we're", "they're", "you're",
        "that's", "there's", "what's", "let's", "our", "your", "but", "because", "too", "very", "really", "know", "see",
        "look", "come", "back", "right", "left", "down", "about", "into", "more", "guys", "man", "okay",
    };
}
