using System.Diagnostics;
using GVT.Core.Language;

namespace GVT.Core.Pipeline;

// 边说边分段发送：按住说话期间，一个分句说完（停顿或逗号）就先翻出去，不等整段说完。
// 发出去的撤不回来，所以宁可晚一点：太短的、话明显还没说完的，并到下一段。
public sealed partial class TranslationChannel
{
    private const string CutMarks = ".,?!;。，？！；";

    /// <summary>逗号处切：分句至少这么长，后面已经接着说了这么多（说明这个断点不会再改）。中文按字，英文按词。</summary>
    internal const int MinClauseSegment = 6, MinClauseFollow = 3;

    /// <summary>停在这些词上：后面的话还没说出来，先不发。</summary>
    private static readonly string[] ZhOpenEndings =
    [
        "然后", "因为", "但是", "可是", "不过", "所以", "如果", "要是", "是", "就是说", "比如", "比如说", "比方说", "还有", "或者", "而且",
        "的话", "的时候", "之后", "以后", "之前", "那个", "这个", "呃", "嗯", "啊就", "我就", "你就", "他就", "我得", "我说", "他说", "你说",
        "我的", "你的", "他的", "本来", "都不",
    ];
    /// <summary>分句以这些词开头：主句还在后面，连着主句一起发。</summary>
    private static readonly string[] ZhOpenStarts = ["如果", "要是", "因为", "虽然", "就算", "假如", "只要", "除非", "当你", "当我"];
    /// <summary>看分句开头前先跳过的连接词（“但是因为……”）。</summary>
    private static readonly string[] ZhLeadIns = ["但是", "然后", "就是", "所以", "不过", "而且", "呃", "嗯", "哎"];
    /// <summary>以“的”结尾又这么短（“中国的。”“想把我的。”）：多半中心词还没说。</summary>
    private const int ShortDe = 6;

    /// <summary>
    /// 按着说话键时识别结果有更新（paused = 服务端按停顿给了分句终稿）：有能发的一段就单独翻译播出，剩下的继续听。
    /// 这张卡片（id）留给这一段，按键这句换一个新 id 继续显示后面的内容。
    /// </summary>
    private void TrySendSegment(Utterance u, string current, bool paused)
    {
        lock (_lock)
        {
            // 已经松开按键（或被取消）：剩下的部分松键时一起处理
            if (_current != u || u.Epoch != Epoch) return;
            var pending = RemoveSpokenPrefix(current, u.ConsumedText);
            if (pending.Length == 0) return;
            var segment = NextSegment(pending, u.PendingBefore, GuessLanguage(pending, u.Direction.From), paused, _opt.StreamClauses);
            if (!paused) u.PendingBefore = pending;
            if (segment.Length == 0) return;

            var segId = u.Id;
            u.Id = Interlocked.Increment(ref _nextId);
            u.ConsumedText += segment;
            u.PendingBefore = RemoveSpokenPrefix(current, u.ConsumedText);

            var seg = new Utterance(segId, u.Epoch, u.Token)
            {
                Direction = u.Direction,
                EndTicks = Stopwatch.GetTimestamp(),
                PanSum = u.PanSum,
                EnergySum = u.EnergySum,
            };
            seg.Slot = _player.Enqueue(segId, seg.Epoch);
            seg.Urgent = IsUrgent(u.Recorded, u.ConsumedText);
            var rec = new LatencyRecord { Channel = _opt.Name, Id = segId };
            _inFlight[segId] = (seg, rec);
            Interlocked.Increment(ref _processing);
            SetStage(ChannelStage.Processing);
            Log.Info($"{_opt.Name}#{segId} 边说边翻：先发出“{segment}”");
            var say = TrimStray(segment);
            _ = Task.Run(() => ProcessSegmentAsync(seg, rec, say));
        }
    }

    /// <summary>
    /// 还没发出去的识别文字里，现在可以发哪一段（开头到某个标点）。没有可发的返回空串。
    /// </summary>
    /// <param name="pending">还没发出去的部分。</param>
    /// <param name="previous">上一次识别结果里还没发出去的部分（逗号处要连续两次一致才发）。</param>
    /// <param name="paused">识别服务按停顿给了分句终稿：结尾处可以直接发。</param>
    /// <param name="clauses">也在说话中途的逗号处切。</param>
    internal static string NextSegment(string pending, string previous, string language, bool paused, bool clauses)
    {
        var rules = Rules(language);
        for (int i = pending.Length - 1; i > 0; i--)
        {
            if (!CutMarks.Contains(pending[i])) continue;
            // “3.5”这类数字里的点不算断句
            if (i + 1 < pending.Length && char.IsDigit(pending[i - 1]) && char.IsDigit(pending[i + 1])) continue;
            var segment = pending[..(i + 1)].Trim();
            var follow = pending[(i + 1)..].Trim();
            bool atPause = paused && !follow.Any(char.IsLetterOrDigit);
            if (atPause)
            {
                // 停顿处要是成句的（句号、问号、叹号结尾，不只是一个语气字）
                if (!rules.IsCompleteSegment(segment)) continue;
            }
            else
            {
                if (!clauses || rules.ContentLength(segment) < MinClauseSegment || rules.ContentLength(follow) < MinClauseFollow) continue;
                if (AgreedPrefix(segment, previous).Length < segment.Length) continue;
            }
            if (LeftOpen(segment, language)) continue;
            return segment;
        }
        return "";
    }

    /// <summary>
    /// 本机听出停顿了、识别结果也不再变：还没发出去的部分能不能整段先发（这时识别还没给句末标点）。
    /// </summary>
    internal static string PausedSegment(string pending, string language)
    {
        var segment = pending.Trim();
        return Rules(language).ContentLength(segment) < 2 || LeftOpen(segment, language) ? "" : segment;
    }

    /// <summary>这段话明显还没说完（停在连接词上、条件句还没接主句、英文停在 the / to 上）。</summary>
    internal static bool LeftOpen(string segment, string language)
    {
        var core = segment.TrimEnd([.. CutMarks, '…', ' ']);
        if (core.Length == 0) return true;
        if (language != Lang.Zh) return Rules(language).EndsUnfinished(core);
        if (ZhOpenEndings.Any(w => core.EndsWith(w, StringComparison.Ordinal))) return true;
        if (core[^1] == '的' && ChineseRules.Meaningful(core) <= ShortDe && !core.EndsWith("是的", StringComparison.Ordinal) && !core.EndsWith("好的", StringComparison.Ordinal))
            return true;
        var last = core[(core.LastIndexOfAny([.. CutMarks]) + 1)..].TrimStart();
        while (ZhLeadIns.FirstOrDefault(w => last.StartsWith(w, StringComparison.Ordinal)) is { } lead) last = last[lead.Length..].TrimStart();
        return ZhOpenStarts.Any(w => last.StartsWith(w, StringComparison.Ordinal));
    }

    /// <summary>停顿阈值调低后，开头偶尔多认出一个单独成句的“你。”“是。”“我。”（按键声或半个音节）：后面还有话时去掉。</summary>
    internal static string TrimStray(string text)
    {
        var t = text.TrimStart();
        while (t.Length > 2 && t[0] is '你' or '是' or '我' && t[1] == '。' && t[2..].Any(char.IsLetterOrDigit)) t = t[2..].TrimStart();
        return t;
    }

    /// <summary>能单独发出去的分句：以句末标点结尾、内容够多，且不是停在半截（见各语言的 LanguageRules）。</summary>
    internal static bool IsCompleteSegment(string text) => Rules(LanguageText.Guess(text)).IsCompleteSegment(text);

    /// <summary>
    /// 识别结果里去掉已经单独发出去的部分。识别可能改了前面几个字，所以不只按字数切：
    /// 在估计的位置附近找发出去那段的最后几个字，找不到才按字数。
    /// </summary>
    internal static string RemoveSpokenPrefix(string text, string sent)
    {
        if (string.IsNullOrEmpty(sent)) return text;
        if (text.StartsWith(sent, StringComparison.Ordinal)) return text[sent.Length..].TrimStart();
        var letters = new List<(char C, int At)>(text.Length);
        for (int i = 0; i < text.Length; i++)
            if (char.IsLetterOrDigit(text[i])) letters.Add((char.ToLowerInvariant(text[i]), i));
        var said = sent.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        int count = said.Length, tail = Math.Min(3, said.Length), cut = -1;
        for (int shift = 0; shift <= 4 && cut < 0 && tail > 0; shift++)
        {
            foreach (var end in shift == 0 ? new[] { count } : [count - shift, count + shift])
            {
                if (end < tail || end > letters.Count) continue;
                bool same = true;
                for (int k = 0; k < tail && same; k++) same = letters[end - tail + k].C == said[count - tail + k];
                if (!same) continue;
                cut = end;
                break;
            }
        }
        if (cut < 0) cut = Math.Min(count, letters.Count);
        if (cut >= letters.Count) return "";
        int from = cut == 0 ? 0 : letters[cut - 1].At + 1;
        while (from < text.Length && !char.IsLetterOrDigit(text[from])) from++;
        return text[from..];
    }
}
