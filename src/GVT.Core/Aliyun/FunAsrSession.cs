using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using GVT.Core.Audio;
using GVT.Core.Config;

namespace GVT.Core.Aliyun;

/// <summary>
/// 实时识别（fun-asr-realtime / qwen-audio-3.1-asr-flash-message / -streaming，协议相同）：一句话一个任务。创建后立刻在后台建连，期间到达的音频先缓存，
/// 连上后一次性补发，所以建连时间与用户说话时间重叠，不增加句末延迟。
/// </summary>
public sealed class FunAsrSession : ISentenceAsr
{
    private readonly DashScopeConfig _cfg;
    private readonly string _apiKey;
    private readonly string _taskId = DashScopeSocket.NewTaskId();
    private readonly Channel<byte[]> _audio = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly SortedDictionary<long, string> _finals = new();
    private readonly SortedDictionary<long, List<GVT.Core.Pipeline.AsrWord>> _finalWords = new();
    private readonly List<float> _pcm = new(); // 本句音频副本，用于找回被吞掉的停顿
    private readonly object _lock = new();
    private string _partial = "";
    private long _samples;
    private int _inTokens, _outTokens;
    private double _billedSeconds;
    /// <summary>最近一次请求里热词占的输入 token。</summary>
    private static volatile int _hotwordTokens;
    private int _charged;
    private Action<Charge>? _onCharge;
    private DashScopeSocket? _socket;
    private Task? _run;

    /// <summary>调试用：服务端原始 JSON。</summary>
    public event Action<string>? RawMessage;
    public event Action<string>? Partial;
    public event Action<long, string>? SentenceFinal;
    public double AudioSeconds => Interlocked.Read(ref _samples) / 16000.0;
    public float[] CapturedAudio { get { lock (_pcm) return _pcm.ToArray(); } }
    public string Model { get; private set; } = "";

    private FunAsrSession(DashScopeConfig cfg, string apiKey)
    {
        _cfg = cfg;
        _apiKey = apiKey;
    }

    public static FunAsrSession Start(DashScopeConfig cfg, string apiKey, AsrRequest req, Action<Charge>? onCharge = null)
    {
        var s = new FunAsrSession(cfg, apiKey) { Model = string.IsNullOrWhiteSpace(req.Model) ? cfg.AsrModel : req.Model!, _onCharge = onCharge };
        s._run = Task.Run(() => s.RunAsync(req));
        return s;
    }

    public void Push(ReadOnlySpan<float> samples16k)
    {
        if (samples16k.Length == 0) return;
        Interlocked.Add(ref _samples, samples16k.Length);
        lock (_pcm) foreach (var s in samples16k) _pcm.Add(s);
        _audio.Writer.TryWrite(PcmConvert.FloatToPcm16(samples16k));
    }

    private async Task RunAsync(AsrRequest req)
    {
        try
        {
            var ct = _cts.Token;
            _socket = await DashScopeSocket.ConnectAsync(_cfg.WebSocketUrl, _apiKey, ct).ConfigureAwait(false);
            _socket.JsonMessage += OnJson;
            _socket.Closed += ex =>
            {
                var err = new DashScopeException("识别连接已断开" + (ex != null ? $"：{ex.Message}" : ""));
                _started.TrySetException(err);
                _finished.TrySetException(err);
            };

            var parameters = BuildParameters(Model, req);
            object input = string.IsNullOrWhiteSpace(req.Context)
                ? new { }
                : new { context = new[] { new { role = "user", content = new[] { new { type = "input_text", text = req.Context } } } } };

            await _socket.SendJsonAsync(new
            {
                header = new { action = "run-task", task_id = _taskId, streaming = "duplex" },
                payload = new
                {
                    task_group = "audio",
                    task = "asr",
                    function = "recognition",
                    model = Model,
                    parameters,
                    input,
                },
            }, ct).ConfigureAwait(false);

            await _started.Task.WaitAsync(TimeSpan.FromMilliseconds(_cfg.RequestTimeoutMs), ct).ConfigureAwait(false);

            // 发送音频：把积压的块合并成一条消息，追赶建连期间缓存的数据
            var reader = _audio.Reader;
            var batch = new MemoryStream();
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                batch.SetLength(0);
                while (batch.Length < 32000 && reader.TryRead(out var chunk)) batch.Write(chunk);
                if (batch.Length > 0)
                    await _socket.SendBinaryAsync(batch.ToArray(), ct).ConfigureAwait(false);
            }

            await _socket.SendJsonAsync(new
            {
                header = new { action = "finish-task", task_id = _taskId, streaming = "duplex" },
                payload = new { input = new { } },
            }, ct).ConfigureAwait(false);

            await _finished.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _started.TrySetException(ex);
            _finished.TrySetException(ex);
        }
    }

    /// <summary>qwen-audio 系列支持即时热词、文本润色，且默认不返回中间结果（要手动打开，字幕和断句判断都要用）。</summary>
    internal static Dictionary<string, object> BuildParameters(string model, AsrRequest req)
    {
        var p = new Dictionary<string, object> { ["format"] = "pcm", ["sample_rate"] = 16000 };
        if (!string.IsNullOrWhiteSpace(req.LanguageHint)) p["language_hints"] = new[] { req.LanguageHint };
        bool qwenAudio = model.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase);
        if (qwenAudio && req.Hotwords is { Count: > 0 }) p["vocabulary"] = req.Hotwords;
        if (!string.IsNullOrWhiteSpace(req.VocabularyId)) p["vocabulary_id"] = req.VocabularyId!;
        if (req.MaxSentenceSilenceMs is int silence && !qwenAudio) p["max_sentence_silence"] = Math.Clamp(silence, 200, 6000);
        if (model.Contains("-message", StringComparison.OrdinalIgnoreCase))
        {
            p["intermediate_result_enabled"] = true;
            if (req.DisfluencyRemoval) p["disfluency_removal_enabled"] = true;
        }
        return p;
    }

    private void OnJson(JsonElement msg)
    {
        RawMessage?.Invoke(msg.GetRawText());
        switch (DashScopeSocket.EventOf(msg))
        {
            case "task-started":
                _started.TrySetResult();
                break;
            case "result-generated":
                HandleResult(msg);
                break;
            case "task-finished":
                ReadUsage(msg);
                _finished.TrySetResult(FinalText());
                break;
            case "task-failed":
                var err = new DashScopeException("识别失败 " + DashScopeSocket.ErrorOf(msg));
                _started.TrySetException(err);
                _finished.TrySetException(err);
                break;
        }
    }

    private void ReadUsage(JsonElement msg)
    {
        if (msg.TryGetProperty("payload", out var p) && p.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            if (u.TryGetProperty("input_tokens", out var i) && i.ValueKind == JsonValueKind.Number) _inTokens = i.GetInt32();
            if (u.TryGetProperty("output_tokens", out var o) && o.ValueKind == JsonValueKind.Number) _outTokens = o.GetInt32();
            if (u.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number) _billedSeconds = d.GetDouble();
        }
    }

    /// <summary>
    /// 上报用量，只报一次。平台返回了就用平台的（fun-asr 按秒，qwen-audio 按 token）；没等到结果就取消的，按已经发出的声音估
    /// （qwen-audio 实测每秒约 12 个输入 token、3 个输出 token，热词另算，按上一次的多出来的部分加上）。
    /// </summary>
    private void ReportCharge()
    {
        if (!_started.Task.IsCompletedSuccessfully || Interlocked.Exchange(ref _charged, 1) != 0) return;
        var seconds = _billedSeconds > 0 ? _billedSeconds : AudioSeconds;
        if (_inTokens > 0) _hotwordTokens = Math.Max(0, _inTokens - (int)(seconds * 12));
        Charge.Report(!Pricing.For(ServiceKind.Asr, Model).ByTokens || Pricing.Find(Model) == null
            ? new Charge(ServiceKind.Asr, Model, Seconds: seconds)
            : _inTokens + _outTokens > 0
                ? new Charge(ServiceKind.Asr, Model, InputTokens: _inTokens, OutputTokens: _outTokens)
                : new Charge(ServiceKind.Asr, Model, InputTokens: (long)Math.Ceiling(seconds * 12) + _hotwordTokens, OutputTokens: (long)Math.Ceiling(seconds * 3)), _onCharge);
    }

    private void HandleResult(JsonElement msg)
    {
        if (!msg.TryGetProperty("payload", out var p) || !p.TryGetProperty("output", out var o) || !o.TryGetProperty("sentence", out var s))
            return;
        if (s.TryGetProperty("heartbeat", out var hb) && hb.ValueKind == JsonValueKind.True) return;
        var text = s.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        long id = s.TryGetProperty("sentence_id", out var sid) && sid.ValueKind == JsonValueKind.Number ? sid.GetInt64() : 0;
        bool end = s.TryGetProperty("sentence_end", out var se) && se.ValueKind == JsonValueKind.True;
        List<GVT.Core.Pipeline.AsrWord>? words = null;
        if (end && s.TryGetProperty("words", out var ws) && ws.ValueKind == JsonValueKind.Array)
        {
            words = new();
            foreach (var w in ws.EnumerateArray())
                words.Add(new GVT.Core.Pipeline.AsrWord(
                    w.TryGetProperty("begin_time", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : 0,
                    w.TryGetProperty("end_time", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : 0,
                    w.TryGetProperty("text", out var wt) ? wt.GetString() ?? "" : "",
                    w.TryGetProperty("punctuation", out var wp) ? wp.GetString() ?? "" : ""));
        }
        lock (_lock)
        {
            if (end)
            {
                _finals[id] = text;
                _partial = "";
                if (words is { Count: > 0 }) _finalWords[id] = words;
            }
            else _partial = text;
        }
        Partial?.Invoke(CurrentText(includePartial: true));
        if (end && !string.IsNullOrWhiteSpace(text)) SentenceFinal?.Invoke(id, text);
    }

    /// <summary>最终文本：有字级时间戳时，用原始音频补回被吞掉的停顿。</summary>
    private string FinalText()
    {
        float[] pcm;
        lock (_pcm) pcm = _pcm.ToArray();
        lock (_lock)
        {
            if (_finalWords.Count != _finals.Count) return CurrentText(includePartial: false);
            return string.Join(" ", _finalWords.Values.Select(w => GVT.Core.Pipeline.PauseRestorer.Restore(w, pcm))).Trim();
        }
    }

    public string FinalTextExcept(IReadOnlySet<long> sentenceIds)
    {
        if (sentenceIds.Count == 0) return FinalText();
        float[] pcm;
        lock (_pcm) pcm = _pcm.ToArray();
        lock (_lock)
        {
            var ids = _finals.Keys.Where(id => !sentenceIds.Contains(id)).ToList();
            if (ids.All(_finalWords.ContainsKey))
                return string.Join(" ", ids.Select(id => GVT.Core.Pipeline.PauseRestorer.Restore(_finalWords[id], pcm))).Trim();
            return string.Concat(ids.Select(id => _finals[id])).Trim();
        }
    }

    private string CurrentText(bool includePartial)
    {
        lock (_lock)
        {
            var sb = new StringBuilder();
            foreach (var v in _finals.Values) sb.Append(v);
            if (includePartial) sb.Append(_partial);
            return sb.ToString().Trim();
        }
    }

    public async Task<string> FinishAsync(CancellationToken ct)
    {
        _audio.Writer.TryComplete();
        return await _finished.Task.WaitAsync(TimeSpan.FromMilliseconds(_cfg.AsrFinishTimeoutMs), ct).ConfigureAwait(false);
    }

    public void Abort()
    {
        _audio.Writer.TryComplete();
        _cts.Cancel();
        _finished.TrySetCanceled();
    }

    public async ValueTask DisposeAsync()
    {
        ReportCharge();
        _audio.Writer.TryComplete();
        _cts.Cancel();
        if (_run != null) { try { await _run.ConfigureAwait(false); } catch { } }
        if (_socket != null) await _socket.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
