using System.Diagnostics;
using GVT.Core.Language;

namespace GVT.Core.Pipeline;

// 边听边出译文（接收方向）：队友还没说完时就用识别中间结果翻给浮窗看。
// 翻好的完整分句固定下来，之后只翻新增的部分；停顿时立刻翻一次。草稿只用于显示，不进播报、记录和翻译上下文。
// 草稿有两路：这里的快档翻译，和停顿时用正式模型先翻的那次（见 ShowSpeculation）。
public sealed partial class TranslationChannel
{
    private const string ClauseMarks = ".,?!;。，？！；、";

    /// <summary>一句话的草稿进度。只在它自己的循环里读写。</summary>
    private sealed class Draft
    {
        /// <summary>已经固定下来的原文和它的译文。</summary>
        public string FrozenSource = "", Frozen = "";
        /// <summary>尾部上一次翻的原文、译文（两次译文一致的开头算稳定）。</summary>
        public string SentTail = "", TailText = "";
        public long SentTicks;
    }

    private async Task DraftLoopAsync(Utterance u)
    {
        var started = Stopwatch.GetTimestamp();
        var draft = new Draft();
        try
        {
            while (true)
            {
                await Task.Delay(_opt.DraftPollMs, u.Token).ConfigureAwait(false);
                bool paused;
                lock (_lock)
                {
                    if (_current != u) return;
                    paused = u.Paused;
                }
                if (!_opt.Drafts) return;
                // 停顿了就不等：短句也能早一点看到
                if (!paused && Stopwatch.GetElapsedTime(started).TotalMilliseconds < _opt.DraftAfterMs) continue;
                try { await DraftStepAsync(u, draft, paused).ConfigureAwait(false); }
                catch (Exception ex) when (!u.Token.IsCancellationRequested)
                {
                    // 草稿失败不打扰用户：正式翻译照常做
                    Log.Warn($"{_opt.Name}#{u.Id} 草稿翻译失败：{ex.Message}");
                    draft.SentTicks = Stopwatch.GetTimestamp();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>看一眼现在的识别结果：有新的完整分句，或者隔了够久（或停顿了）又多了字，就翻一次。</summary>
    private async Task DraftStepAsync(Utterance u, Draft draft, bool paused)
    {
        if (DraftText(u) is not var (text, dir)) return;
        var rest = RemoveSpokenPrefix(text, draft.FrozenSource).Trim();
        var (clause, tail) = SplitClause(rest, dir.From);
        bool due = paused || draft.SentTicks == 0 ||Stopwatch.GetElapsedTime(draft.SentTicks).TotalMilliseconds >= _opt.DraftIntervalMs;
        if (clause.Length == 0 && (!due || tail.Length == 0 || SameText(tail, draft.SentTail))) return;
        if (clause.Length == 0 && Rules(dir.From).IsTooShortToGuess(text)) return;

        var context = PeekContext(u.Speaker);
        draft.SentTicks = Stopwatch.GetTimestamp();
        var sw = Stopwatch.StartNew();
        // 有新的完整分句：它和后面剩下的部分同时翻，一起换上去，屏幕上的字不会先缩回去
        var clauseTask = clause.Length > 0 ? _services.Translator.DraftAsync(clause, dir, context, draft.Frozen, u.Token) : null;
        var before = clause.Length > 0 ? JoinDraft(draft.Frozen, clause, dir.From) : draft.Frozen;
        var tailTask = tail.Length > 0 && !IsNoise(tail) ? _services.Translator.DraftAsync(tail, dir, context, before, u.Token) : null;

        if (clauseTask != null)
        {
            var frozen = await clauseTask.ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(frozen.Text)) return;
            draft.FrozenSource = JoinDraft(draft.FrozenSource, clause, dir.From);
            draft.Frozen = JoinDraft(draft.Frozen, frozen.Text, dir.To);
            draft.TailText = "";
            draft.SentTail = "";
        }
        var translated = tailTask == null ? "" : (await tailTask.ConfigureAwait(false)).Text;
        if (tailTask != null) draft.SentTail = tail;
        if (u.Epoch != Epoch || u.Token.IsCancellationRequested) return;

        var agreed = draft.TailText.Length == 0 || translated.Length == 0 ? "" : AgreedPrefix(translated, draft.TailText);
        draft.TailText = translated;
        var stable = agreed.Length == 0 ? draft.Frozen : JoinDraft(draft.Frozen, agreed, dir.To);
        var pale = translated[agreed.Length..];
        if (agreed.Length == 0 && pale.Length > 0 && draft.Frozen.Length > 0) pale = JoinDraft(draft.Frozen, pale, dir.To)[draft.Frozen.Length..];
        if (stable.Length + pale.Length == 0) return;
        if (ShowDraft(u, text, stable, pale, careful: false))
            Log.Info($"{_opt.Name}#{u.Id} 草稿 {sw.ElapsedMilliseconds} ms：{text} → {stable}{pale}");
    }

    /// <summary>
    /// 把一版草稿放到卡片上。两路草稿谁后到不一定：盖住的原话更少的不能换掉更多的，
    /// 盖住一样多时正式模型那版不被快档的换掉。卡片已经有正式译文时界面不会显示草稿。
    /// </summary>
    private bool ShowDraft(Utterance u, string source, string stable, string pale, bool careful)
    {
        int covers = source.Count(char.IsLetterOrDigit);
        lock (u.DraftLock)
        {
            if (u.Epoch != Epoch || u.Token.IsCancellationRequested) return false;
            if (covers < u.DraftCovers || covers == u.DraftCovers && u.DraftCareful && !careful) return false;
            (u.DraftCovers, u.DraftCareful, u.DraftShown) = (covers, careful, stable + pale);
            u.Shown = true;
            Emit(u.Id, SubtitleKind.Draft, stable, pale);
            return true;
        }
    }

    /// <summary>停顿时先翻好的译文直接给浮窗看（不用另花请求）：和屏幕上草稿一致的开头保持实色。</summary>
    private void ShowSpeculation(Utterance u, string source, Aliyun.TranslationResult r)
    {
        if (!_opt.Drafts || r.Confidence is not (Aliyun.TranslationConfidence.High or Aliyun.TranslationConfidence.Low) || string.IsNullOrWhiteSpace(r.Text)) return;
        var stable = u.DraftShown.Length == 0 ? "" : AgreedPrefix(r.Text, u.DraftShown);
        ShowDraft(u, source, stable, r.Text[stable.Length..], careful: true);
    }

    /// <summary>现在能拿来翻草稿的识别文字和翻译方向；不该出草稿时返回 null。</summary>
    private (string Text, Config.Direction Direction)? DraftText(Utterance u)
    {
        if (u.Direction.From == u.Direction.To) return null;
        // 自动判断的读法已经是要听的语言（队友在说中文）：不拿指定英文的读法硬翻
        var auto = u.LastPartial.Trim();
        if (auto.Length > 0 && IsAlreadyTarget(DirectionFor(u.Direction, auto, null), auto)) return null;
        var text = SpeculationText(u).Trim();
        if (IsNoise(text) || ShouldDropSource?.Invoke(text) == true) return null;
        var dir = DirectionFor(u.Direction, text, null);
        // 语气词不出草稿：正式处理时也不翻，出了又收回去只会闪一下
        if (_opt.FilterBackchannel && Rules(dir.From).IsBackchannel(text, _opt.KeepSingleWords)) return null;
        return IsAlreadyTarget(dir, text) ? null : (text, dir);
    }

    /// <summary>
    /// 把还没固定的原文分成“可以固定下来的分句”和尾部：最后一个后面还接着话的标点之前算分句
    /// （后面接着话，说明识别不会再改这个断点了）；分句太短不单独固定。
    /// </summary>
    internal static (string Clause, string Tail) SplitClause(string text, string language)
    {
        for (int i = text.Length - 2; i > 0; i--)
        {
            if (!ClauseMarks.Contains(text[i])) continue;
            // “3.5”这类数字里的点不算断句
            if (char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1])) continue;
            var after = text[(i + 1)..].Trim();
            if (!after.Any(char.IsLetterOrDigit)) continue;
            var clause = text[..(i + 1)].Trim();
            return Rules(language).IsTooShortToGuess(clause) ? ("", text) : (clause, after);
        }
        return ("", text);
    }

    /// <summary>把两段接起来：中日文直接接（缺标点时补逗号），英文、韩文中间加空格。</summary>
    internal static string JoinDraft(string first, string second, string language)
    {
        if (first.Length == 0) return second;
        if (second.Length == 0) return first;
        if (language is not (Lang.Zh or Lang.Ja)) return first + " " + second;
        return char.IsLetterOrDigit(first[^1]) ? first + (language == Lang.Ja ? "、" : "，") + second : first + second;
    }
}
