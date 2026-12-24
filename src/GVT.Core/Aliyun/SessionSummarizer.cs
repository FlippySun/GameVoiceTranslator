using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Language;

namespace GVT.Core.Aliyun;

/// <summary>本局总结：把这一局的对话文字交给翻译用的同一个模型，写一段简短的总结。</summary>
public static class SessionSummarizer
{
    /// <summary>记录太长时只带最后这么多字符（约一两个小时的对话都放得下）。</summary>
    internal const int MaxTranscriptChars = 24_000;
    private const int TimeoutSeconds = 60;

    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <param name="uiLanguage">总结用界面语言写。</param>
    public static async Task<(string Text, Charge Charge)> SummarizeAsync(DashScopeConfig cfg, string apiKey, IReadOnlyList<TranscriptLine> lines, string gameName, string uiLanguage,
        LanguageConfig languages, CancellationToken ct)
    {
        var (system, user) = BuildMessages(lines, gameName, uiLanguage, languages);
        var body = new
        {
            model = cfg.LlmModel,
            temperature = 0.3,
            max_tokens = 900,
            enable_thinking = false,
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.CompatibleBaseUrl.TrimEnd('/') + "/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        string json;
        try
        {
            using var resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new DashScopeException($"总结请求失败 HTTP {(int)resp.StatusCode}: {(json.Length > 300 ? json[..300] : json)}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("总结请求超时");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        // 和翻译一样记进花费累计
        var charge = root.TryGetProperty("usage", out var u)
            ? new Charge(ServiceKind.Translate, cfg.LlmModel,
                InputTokens: u.TryGetProperty("prompt_tokens", out var i) ? i.GetInt64() : 0,
                OutputTokens: u.TryGetProperty("completion_tokens", out var o) ? o.GetInt64() : 0)
            : new Charge(ServiceKind.Translate, cfg.LlmModel);
        Charge.Report(charge, null);
        var text = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        text = Clean(text);
        return text.Length > 0 ? (text, charge) : throw new DashScopeException("总结请求失败：模型没有返回内容");
    }

    internal static (string System, string User) BuildMessages(IReadOnlyList<TranscriptLine> lines, string gameName, string uiLanguage, LanguageConfig? languages = null)
    {
        var system = SystemPrompt(gameName, uiLanguage, languages ?? new LanguageConfig());
        bool chinese = uiLanguage == Lang.Zh;

        // 对方听到过的句子（译音或原声）；整局都没有时（例如全是语气词）把有内容的都带上
        var used = lines.Where(l => l.InTalk).ToList();
        if (used.Count == 0) used = lines.ToList();

        var picked = new List<string>();
        int chars = 0;
        for (int i = used.Count - 1; i >= 0; i--)
        {
            var l = used[i];
            var line = $"{l.Time:HH:mm} {l.Speaker}: {l.Source}" + (l.Translation.Length > 0 ? $" => {l.Translation}" : "");
            if (chars + line.Length > MaxTranscriptChars && picked.Count > 0) break;
            picked.Add(line);
            chars += line.Length + 1;
        }
        picked.Reverse();
        if (picked.Count < used.Count) picked.Insert(0, chinese ? "（前面部分从略）" : "(earlier part omitted)");
        return (system, string.Join("\n", picked));
    }

    private static string SystemPrompt(string gameName, string uiLanguage, LanguageConfig languages)
    {
        // 中→英、英→中这组（原来的默认）保持原来的写法
        bool classic = languages is { Speak: Lang.Zh, Send: Lang.En, Mate: Lang.En, Hear: Lang.Zh };
        if (classic && uiLanguage == Lang.En)
            return $"You summarize one session of voice chat between teammates playing {gameName}, for the player labelled \"me\". The transcript comes from speech recognition, so some words may be wrong. "
                + "Lines by \"me\" are Chinese followed by the English sent to teammates; teammates' lines are English followed by a Chinese translation. Lines without => were heard as they are. "
                + "Use only what is in the transcript; never invent events, places or results, and say \"probably\" when unsure. "
                + "Write plain English text (no Markdown symbols), under 150 words, in these sections, each title on its own line:\n"
                + "What happened\nWhat teammates said\nWorth remembering (1–3 English phrases from this session worth learning, with a short explanation; leave the section out if there is nothing useful)";
        if (classic && uiLanguage == Lang.Zh)
            return $"你在帮玩家整理一局游戏（{gameName}）里和队友的语音交流，读者就是记录里的“我”。记录来自语音识别，可能有听错的词。"
                + "“我”那几行是中文，=> 后面是发给队友的英文；队友那几行是英文，=> 后面是中文译文；没有 => 的行是原话直接听到的。"
                + "只根据记录里的内容写，不要编造事件、地点或结果，拿不准的说“可能”。"
                + "用简体中文，纯文本（不要任何 Markdown 符号），250 字以内，按下面三段写，每段标题单独一行：\n"
                + "本局经过\n队友说了什么\n可以记一下（这局里出现的、值得记住的英文说法 1–3 个，附中文意思；没有值得记的就省略这一段）";

        string Name(string code) => Lang.Get(code).EnglishName;
        var reader = uiLanguage == Lang.Zh ? "Simplified Chinese" : Name(uiLanguage);
        var learn = languages.Mate == uiLanguage ? ""
            : $"\nWorth remembering (1–3 {Name(languages.Mate)} phrases from this session worth learning, with a short explanation; leave the section out if there is nothing useful)";
        return $"You summarize one session of voice chat between teammates playing {gameName}, for the player labelled \"me\". The transcript comes from speech recognition, so some words may be wrong. "
            + $"Lines by \"me\" are usually {Name(languages.Speak)}, followed by => what teammates heard in {Name(languages.Send)}. "
            + $"Teammates' lines are what they said (usually {Name(languages.Mate)}), followed by => the {Name(languages.Hear)} translation. Lines without => were heard as they are. "
            + "Use only what is in the transcript; never invent events, places or results, and say \"probably\" when unsure. "
            + $"Write in {reader}, plain text (no Markdown symbols), under 150 words (about 250 characters for Chinese, Japanese or Korean), "
            + $"in these sections, each title on its own line and written in {reader}:\nWhat happened\nWhat teammates said{learn}";
    }

    /// <summary>模型偶尔还是带上 Markdown 记号：去掉，界面上按纯文本显示。</summary>
    internal static string Clean(string s)
        => System.Text.RegularExpressions.Regex.Replace(s.Replace("**", "").Replace("```", ""), @"(?m)^\s*#{1,6}\s*", "").Trim();
}
