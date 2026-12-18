using GVT.Core.Audio;

namespace GVT.App.Services;

/// <summary>
/// 录一段麦克风（声音复刻的样本）：用“按住说话”的同一个麦克风，保持设备原采样率，多声道取平均成单声道。
/// </summary>
public sealed class MicRecorder : IDisposable
{
    private readonly object _lock = new();
    private readonly List<float> _samples = new();
    private CaptureSource? _source;

    public int SampleRate { get; private set; }
    public bool Recording => _source != null;
    /// <summary>当前音量（dBFS），给音量条用。</summary>
    public float LevelDb => _source?.LastPeakDb ?? -120f;
    public double Seconds { get { lock (_lock) return SampleRate == 0 ? 0 : _samples.Count / (double)SampleRate; } }

    /// <summary>录到最长时长时自动停止（在录音线程上触发）。</summary>
    public event Action? AutoStopped;

    public void Start(string micDevice, double maxSeconds)
    {
        Stop();
        lock (_lock) _samples.Clear();
        var dev = DeviceCatalog.FindCapture(micDevice);
        var src = new CaptureSource(dev) { SkipInitialMs = 200 };
        SampleRate = src.SampleRate;
        int ch = src.Channels;
        src.Data += data =>
        {
            bool full;
            lock (_lock)
            {
                for (int i = 0; i + ch <= data.Length; i += ch)
                {
                    float s = 0;
                    for (int c = 0; c < ch; c++) s += data[i + c];
                    _samples.Add(s / ch);
                }
                full = _samples.Count >= maxSeconds * SampleRate;
            }
            if (full) { Task.Run(() => { Stop(); AutoStopped?.Invoke(); }); }
        };
        _source = src;
        src.Start();
    }

    /// <summary>停止并返回录到的单声道音频。</summary>
    public float[] Stop()
    {
        var src = _source;
        _source = null;
        src?.Dispose();
        lock (_lock) return _samples.ToArray();
    }

    public void Dispose() => Stop();
}
