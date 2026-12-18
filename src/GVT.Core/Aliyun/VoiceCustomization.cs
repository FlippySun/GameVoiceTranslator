using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GVT.Core.Config;

namespace GVT.Core.Aliyun;

/// <summary>音色定制的结果。Status：复刻音色的审核状态（OK / DEPLOYING / UNDEPLOYED），没返回时为 null。</summary>
public sealed record CustomVoiceResult(string VoiceId, byte[]? PreviewWav)
{
    public string? Status { get; init; }
}

/// <summary>
/// 音色定制（voice-enrollment）：
/// 音色设计 = 用一句话描述生成新音色；声音复刻 = 用一段录音（Base64 Data URI）复刻音色。
/// 生成的音色绑定 target_model（这里用 qwen-audio-3.1-tts-flash），之后像系统音色一样使用。
/// </summary>
public sealed class VoiceCustomization(DashScopeConfig cfg, string apiKey)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

    public Task<CustomVoiceResult> DesignAsync(string prompt, string previewText, string prefix, string language, string targetModel, CancellationToken ct)
        => PostAsync(new
        {
            model = "voice-enrollment",
            input = new
            {
                action = "create_voice",
                target_model = targetModel,
                voice_prompt = prompt,
                preview_text = previewText,
                prefix,
                language_hints = new[] { language },
            },
            parameters = new { sample_rate = 24000, response_format = "wav" },
        }, ct);

    /// <summary>
    /// 声音复刻：上传一段录音（WAV），返回新音色的 ID。创建后要经过平台审核，状态变成 OK 才能用（见 WaitReadyAsync）。
    /// </summary>
    /// <param name="sampleLanguage">录音里说的是什么语言（zh / en），只用来帮助平台理解样本，不决定合成语言。</param>
    /// <param name="preprocess">降噪和音量规整：游戏耳麦、环境有噪声时开；安静环境关掉更像本人。</param>
    /// <param name="maxPromptSeconds">平台最多用样本里的多少秒（3–30）。</param>
    public Task<CustomVoiceResult> CloneAsync(byte[] wav, string prefix, string targetModel, CancellationToken ct,
        string sampleLanguage = "zh", bool preprocess = true, int maxPromptSeconds = 20)
        => PostAsync(new
        {
            model = "voice-enrollment",
            input = new
            {
                action = "create_voice",
                target_model = targetModel,
                prefix,
                audio = "data:audio/wav;base64," + Convert.ToBase64String(wav),
                language_hints = new[] { sampleLanguage },
                enable_preprocess = preprocess,
                max_prompt_audio_length = Math.Clamp(maxPromptSeconds, 3, 30),
            },
        }, ct);

    /// <summary>重录：换一段样本，保留原来的音色 ID（不占新的配额）。之后同样要等审核。</summary>
    public async Task UpdateAsync(string voiceId, byte[] wav, CancellationToken ct, bool preprocess = true)
        => await PostAsync(new
        {
            model = "voice-enrollment",
            input = new
            {
                action = "update_voice",
                voice_id = voiceId,
                audio = "data:audio/wav;base64," + Convert.ToBase64String(wav),
                enable_preprocess = preprocess,
            },
        }, ct).ConfigureAwait(false);

    public async Task DeleteAsync(string voiceId, CancellationToken ct)
        => await PostAsync(new { model = "voice-enrollment", input = new { action = "delete_voice", voice_id = voiceId } }, ct).ConfigureAwait(false);

    /// <summary>查一个音色的状态：OK（能用）/ DEPLOYING（审核中）/ UNDEPLOYED（没通过）；音色不存在时返回 null。</summary>
    public async Task<string?> QueryAsync(string voiceId, CancellationToken ct)
    {
        try
        {
            var r = await PostAsync(new { model = "voice-enrollment", input = new { action = "query_voice", voice_id = voiceId } }, ct).ConfigureAwait(false);
            return r.Status ?? "OK";
        }
        catch (DashScopeException ex) when (LooksNotFound(ex.Message)) { return null; }
    }

    internal static bool LooksNotFound(string message)
        => message.Contains("HTTP 404") || message.Contains("NotFound", StringComparison.OrdinalIgnoreCase)
           || message.Contains("not exist", StringComparison.OrdinalIgnoreCase) || message.Contains("not found", StringComparison.OrdinalIgnoreCase);

    /// <summary>等审核结果：每隔 interval 查一次，直到 OK（返回 true）、UNDEPLOYED 或音色不存在（返回 false），超时抛 TimeoutException。</summary>
    public async Task<bool> WaitReadyAsync(string voiceId, TimeSpan timeout, CancellationToken ct, TimeSpan? interval = null, Action<string>? onStatus = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var s = await QueryAsync(voiceId, ct).ConfigureAwait(false);
            onStatus?.Invoke(s ?? "MISSING");
            if (s == null || s.Equals("UNDEPLOYED", StringComparison.OrdinalIgnoreCase)) return false;
            if (s.Equals("OK", StringComparison.OrdinalIgnoreCase)) return true;
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("音色审核超时，请稍后在“声音”页重试");
            await Task.Delay(interval ?? TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        }
    }

    /// <summary>账号里以 prefix 开头的音色（ID 和状态）。</summary>
    public async Task<List<(string VoiceId, string Status)>> ListAsync(string prefix, CancellationToken ct)
    {
        var json = await PostRawAsync(new { model = "voice-enrollment", input = new { action = "list_voice", prefix, page_index = 0, page_size = 100 } }, ct).ConfigureAwait(false);
        return ParseList(json);
    }

    internal static List<(string VoiceId, string Status)> ParseList(string json)
    {
        var list = new List<(string, string)>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("output", out var o) && o.TryGetProperty("voice_list", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var v in arr.EnumerateArray())
                if (v.TryGetProperty("voice_id", out var id) && id.GetString() is { Length: > 0 } s)
                    list.Add((s, v.TryGetProperty("status", out var st) ? st.GetString() ?? "" : ""));
        return list;
    }

    private async Task<CustomVoiceResult> PostAsync(object body, CancellationToken ct) => Parse(await PostRawAsync(body, ct).ConfigureAwait(false));

    internal static CustomVoiceResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var output = doc.RootElement.TryGetProperty("output", out var o) ? o : default;
        string id = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("voice_id", out var v) ? v.GetString() ?? "" : "";
        string? status = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("status", out var st) ? st.GetString() : null;
        byte[]? preview = null;
        if (output.ValueKind == JsonValueKind.Object && output.TryGetProperty("preview_audio", out var pa)
            && pa.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String)
            preview = Convert.FromBase64String(d.GetString()!);
        return new CustomVoiceResult(id, preview) { Status = status };
    }

    private async Task<string> PostRawAsync(object body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.ApiBaseUrl.TrimEnd('/') + "/services/audio/tts/customization");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new DashScopeException($"音色定制失败 HTTP {(int)resp.StatusCode}: {(json.Length > 400 ? json[..400] : json)}");
        return json;
    }
}
