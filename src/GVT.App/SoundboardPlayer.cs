using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Soundboard;

namespace GVT.App;

/// <summary>
/// 语音包播放：把一段音频放进虚拟麦克风（队友听到），可选同时在自己耳机里播。
/// 单独开播放流，不经过翻译队列；翻译开没开都能用，和译音同时出声时由 Windows 混音。
/// 同一时间只播一段：点另一段会先停掉当前的，再点同一段即停止。
/// </summary>
public static class SoundboardPlayer
{
    private static CancellationTokenSource? _cts;
    private static string? _currentId;
    private static readonly Dictionary<string, (float[] Pcm, int Rate)> Cache = new();

    /// <summary>正在播的语音（没有为 null）。在 UI 线程触发。</summary>
    public static event Action<string?>? PlayingChanged;
    public static string? PlayingId => _currentId;

    public static async Task ToggleAsync(AppConfig cfg, SoundboardStore store, SoundClip clip)
    {
        var wasCurrent = _currentId == clip.Id;
        Stop();
        if (wasCurrent) return;

        var cts = new CancellationTokenSource();
        _cts = cts;
        _currentId = clip.Id;
        PlayingChanged?.Invoke(clip.Id);
        var mixers = new List<OutputMixer>();
        try
        {
            var (pcm, rate) = await Task.Run(() => Decode(store, clip));
            cts.Token.ThrowIfCancellationRequested();
            var outputs = new List<(string Device, float Volume)> { (cfg.Send.OutputDevice, Math.Clamp(cfg.Soundboard.Volume, 0f, 1.5f)) };
            if (cfg.Soundboard.MonitorInHeadphones) outputs.Add((cfg.Receive.HeadphoneDevice, 1f));
            var players = new List<SpeechQueuePlayer>();
            foreach (var (device, volume) in outputs)
            {
                var mixer = new OutputMixer(DeviceCatalog.FindRender(device));
                mixers.Add(mixer);
                var player = new SpeechQueuePlayer(mixer.SampleRate, mixer.Channels, rate)
                {
                    Volume = volume,
                    MaxSlotAgeSeconds = 3600,
                    StallTimeoutSeconds = 3600,
                    HeadOfLineSeconds = 0,
                };
                mixer.AddInput(player);
                var slot = player.Enqueue(1, 0, clip.Name);
                player.Append(slot, pcm);
                player.Complete(slot);
                players.Add(player);
            }
            foreach (var m in mixers) m.Start();
            await Task.Delay(150, cts.Token);
            while (players.Any(p => p.PendingCount > 0)) await Task.Delay(40, cts.Token);
            await Task.Delay(120, cts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var m in mixers) m.Dispose();
            if (_currentId == clip.Id && _cts == cts)
            {
                _currentId = null;
                _cts = null;
                PlayingChanged?.Invoke(null);
            }
        }
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        if (_currentId != null) { _currentId = null; PlayingChanged?.Invoke(null); }
    }

    /// <summary>删掉一段后清掉它的解码缓存。</summary>
    public static void Forget(string id) { lock (Cache) Cache.Remove(id); }

    private static (float[], int) Decode(SoundboardStore store, SoundClip clip)
    {
        lock (Cache)
            if (Cache.TryGetValue(clip.Id, out var hit)) return hit;
        var r = SoundDecoder.DecodeMono(store.PathOf(clip));
        // 自带语音包按响度统一过音量
        if (Math.Abs(clip.Gain - 1f) > 0.01f && clip.Gain > 0)
            for (int i = 0; i < r.Samples.Length; i++) r.Samples[i] = Math.Clamp(r.Samples[i] * clip.Gain, -1f, 1f);
        lock (Cache) Cache[clip.Id] = r;
        return r;
    }
}
