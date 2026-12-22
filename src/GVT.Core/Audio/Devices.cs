using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GVT.Core.Audio;

public static class DeviceCatalog
{
    public static IReadOnlyList<string> ListRender() => List(DataFlow.Render);
    public static IReadOnlyList<string> ListCapture() => List(DataFlow.Capture);

    private static IReadOnlyList<string> List(DataFlow flow)
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(flow, DeviceState.Active).Select(d => d.FriendlyName).ToList();
    }

    public static MMDevice FindRender(string nameContains) => Find(DataFlow.Render, nameContains);
    public static MMDevice FindCapture(string nameContains) => Find(DataFlow.Capture, nameContains);

    /// <summary>名称留空 = Windows 默认设备；否则按子串（不区分大小写）匹配。找不到就抛出带候选列表的异常，绝不偷偷换设备。</summary>
    private static MMDevice Find(DataFlow flow, string nameContains)
    {
        var en = new MMDeviceEnumerator();
        if (string.IsNullOrWhiteSpace(nameContains))
            return en.GetDefaultAudioEndpoint(flow, Role.Multimedia);

        var all = en.EnumerateAudioEndPoints(flow, DeviceState.Active).ToList();
        var hit = all.FirstOrDefault(d => d.FriendlyName.Contains(nameContains, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;
        var kind = flow == DataFlow.Render ? "播放" : "录音";
        throw new DeviceNotFoundException(
            $"找不到包含“{nameContains}”的{kind}设备。当前可用：{string.Join(" | ", all.Select(d => d.FriendlyName))}");
    }

    /// <summary>
    /// 找回刚才用的那个设备：先按系统里的设备编号认，编号变了（换了 USB 口）再按完全相同的名字认，
    /// 同名的有好几个就不猜。没找到返回 null，绝不换成别的设备。
    /// </summary>
    public static MMDevice? FindAgain(bool render, string id, string friendlyName)
    {
        using var en = new MMDeviceEnumerator();
        var all = en.EnumerateAudioEndPoints(render ? DataFlow.Render : DataFlow.Capture, DeviceState.Active).ToList();
        int i = MatchAgain(all.Select(d => (d.ID, d.FriendlyName)).ToList(), id, friendlyName);
        return i < 0 ? null : all[i];
    }

    internal static int MatchAgain(IReadOnlyList<(string Id, string Name)> devices, string id, string friendlyName)
    {
        for (int i = 0; i < devices.Count; i++)
            if (string.Equals(devices[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
        var same = Enumerable.Range(0, devices.Count).Where(i => string.Equals(devices[i].Name, friendlyName, StringComparison.OrdinalIgnoreCase)).ToList();
        return same.Count == 1 ? same[0] : -1;
    }

    public static bool LooksVirtualCable(string friendlyName)
        => friendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
        || friendlyName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
        || friendlyName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase);
}

public sealed class DeviceNotFoundException(string message) : Exception(message);

/// <summary>WASAPI 共享模式采集，统一转换成交错 float。</summary>
public sealed class CaptureSource : IDisposable
{
    private readonly WasapiCapture _capture;
    private readonly bool _isFloat;
    private readonly int _bytesPerSample;

    public string DeviceName { get; }
    public string DeviceId { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public volatile float LastPeakDb = -120f;

    /// <summary>开始录音后丢弃的时长：虚拟线开始录音时会先吐出一段上次残留的缓存。</summary>
    public int SkipInitialMs { get; set; } = 300;
    private long _startTicks;

    /// <summary>采集线程上回调：交错 float 样本。</summary>
    public event Action<float[]>? Data;
    public event Action<Exception?>? Stopped;

    public CaptureSource(MMDevice device, int bufferMs = 20)
    {
        DeviceName = device.FriendlyName;
        DeviceId = device.ID;
        _capture = new WasapiCapture(device, true, bufferMs);
        var wf = _capture.WaveFormat;
        SampleRate = wf.SampleRate;
        Channels = wf.Channels;
        _bytesPerSample = wf.BitsPerSample / 8;
        // 共享模式的混音格式几乎总是 32 位浮点（可能以 Extensible 形式出现）
        _isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
                   || (wf.Encoding == WaveFormatEncoding.Extensible && wf.BitsPerSample == 32);
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public void Start()
    {
        _startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _capture.StartRecording();
    }
    public void Stop() { try { _capture.StopRecording(); } catch { /* 设备可能已移除 */ } }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;
        if (System.Diagnostics.Stopwatch.GetElapsedTime(_startTicks).TotalMilliseconds < SkipInitialMs) return;
        float[] samples;
        var bytes = e.Buffer.AsSpan(0, e.BytesRecorded);
        if (_isFloat)
        {
            samples = new float[e.BytesRecorded / 4];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, e.BytesRecorded);
        }
        else if (_bytesPerSample == 2)
        {
            samples = PcmConvert.Pcm16ToFloat(bytes);
        }
        else if (_bytesPerSample == 3)
        {
            int n = e.BytesRecorded / 3;
            samples = new float[n];
            for (int i = 0; i < n; i++)
            {
                int v = (bytes[3 * i] << 8) | (bytes[3 * i + 1] << 16) | (bytes[3 * i + 2] << 24);
                samples[i] = v / 2147483648f;
            }
        }
        else
        {
            int n = e.BytesRecorded / 4;
            samples = new float[n];
            for (int i = 0; i < n; i++) samples[i] = BitConverter.ToInt32(bytes.Slice(4 * i, 4)) / 2147483648f;
        }
        LastPeakDb = PcmConvert.PeakDb(samples);
        Data?.Invoke(samples);
    }

    public void Dispose()
    {
        Stop();
        _capture.Dispose();
    }
}

/// <summary>某个播放设备上的混音器：所有输入都是设备混音格式（float、设备采样率与声道数）。</summary>
public sealed class OutputMixer : IDisposable
{
    private readonly WasapiOut _out;
    private readonly NAudio.Wave.SampleProviders.MixingSampleProvider _mixer;

    public string DeviceName { get; }
    public string DeviceId { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public event Action<Exception?>? Stopped;

    public OutputMixer(MMDevice device, int latencyMs = 40)
    {
        DeviceName = device.FriendlyName;
        DeviceId = device.ID;
        var mix = device.AudioClient.MixFormat;
        SampleRate = mix.SampleRate;
        Channels = mix.Channels;
        _mixer = new NAudio.Wave.SampleProviders.MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels))
        {
            ReadFully = true,
        };
        _out = new WasapiOut(device, AudioClientShareMode.Shared, true, latencyMs);
        _out.Init(_mixer);
        _out.PlaybackStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    /// <summary>加一路声音。格式和设备不一样时（设备接回来后换了采样率或声道数）自动转换。</summary>
    public void AddInput(ISampleProvider input) => _mixer.AddMixerInput(Adapt(input, SampleRate, Channels));

    internal static ISampleProvider Adapt(ISampleProvider input, int rate, int channels)
    {
        if (input.WaveFormat.Channels != channels) input = new ChannelMap(input, channels);
        if (input.WaveFormat.SampleRate != rate) input = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(input, rate);
        return input;
    }

    /// <summary>声道数转换：变单声道取平均；变多声道只放前左、前右。</summary>
    private sealed class ChannelMap(ISampleProvider source, int channels) : ISampleProvider
    {
        private float[] _buf = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, channels);

        public int Read(float[] buffer, int offset, int count)
        {
            int inCh = source.WaveFormat.Channels, frames = count / channels;
            if (_buf.Length < frames * inCh) _buf = new float[frames * inCh];
            int got = source.Read(_buf, 0, frames * inCh) / inCh;
            for (int f = 0; f < got; f++)
                for (int c = 0; c < channels; c++)
                {
                    float v = 0;
                    if (channels == 1) { for (int k = 0; k < inCh; k++) v += _buf[f * inCh + k]; v /= inCh; }
                    else if (c < 2) v = _buf[f * inCh + Math.Min(c, inCh - 1)];
                    buffer[offset + f * channels + c] = v;
                }
            return got * channels;
        }
    }
    public void Start() => _out.Play();

    public void Dispose()
    {
        try { _out.Stop(); } catch { }
        _out.Dispose();
    }
}
