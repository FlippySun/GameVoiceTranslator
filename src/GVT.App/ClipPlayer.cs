using GVT.App.Models;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Feedback;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>
/// 在自己的耳机里重听某一句的合成语音。单独开一路播放，不经过翻译队列，
/// 不会发给队友，也不会被队友原声压低/排队影响。同一时间只播一句，再点同一句即停止。
/// 历史记录里的句子：我说的用现在的音色把译文重新合成（合成一次后记住），其他的播当时的原声录音。
/// </summary>
public static class ClipPlayer
{
    private static CancellationTokenSource? _cts;
    private static TimelineItem? _current;

    public static async Task ToggleAsync(AppConfig cfg, TimelineItem item)
    {
        var wasCurrent = _current == item;
        Stop();
        if (wasCurrent) return;

        var cts = new CancellationTokenSource();
        _cts = cts;
        _current = item;
        item.IsPlaying = true;
        try
        {
            using var mixer = new OutputMixer(DeviceCatalog.FindRender(cfg.Receive.HeadphoneDevice));
            float volume = cfg.Receive.TranslationVolume;
            SpeechQueuePlayer player;
            if (item.Audio is { } audio)
            {
                player = Start(mixer, item.AudioRate, volume, item.Primary, out var slot);
                player.Append(slot, audio);
                player.Complete(slot);
            }
            else if (item.CanSynthesize)
            {
                var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException(T("请先保存 API Key"));
                // 用这句当时发出去的语言合成
                var to = item.Languages.Split('>')[^1];
                var voice = cfg.Send.ToTts(cfg.DashScope.TtsModel, GVT.Core.Language.Lang.IsSupported(to) ? to : cfg.Languages.Send);
                int rate = cfg.DashScope.TtsSampleRate;
                player = Start(mixer, rate, volume, item.Primary, out var slot);
                var all = new List<float>();
                ITtsSession session = Qwen3TtsSession.Handles(voice.Model) ? new Qwen3TtsSession(cfg.DashScope, key, voice) : CosyVoiceSession.Prepare(cfg.DashScope, key, voice);
                await using (var tts = session)
                {
                    await tts.SpeakAsync(item.Translation, pcm =>
                    {
                        lock (all) all.AddRange(pcm);
                        player.Append(slot, pcm);
                    }, cts.Token);
                }
                player.Complete(slot);
                // 记住合成结果，再听这句不用再合成
                if (!cts.IsCancellationRequested && all.Count > 0) { item.AudioRate = rate; item.Audio = all.ToArray(); }
            }
            else
            {
                var rec = await Task.Run(() => HistoryLog.ReadRecording(item.RecordingPath), cts.Token);
                if (rec == null) return;
                player = Start(mixer, 16000, volume, item.Primary, out var slot);
                player.Append(slot, rec);
                player.Complete(slot);
            }
            await Task.Delay(150, cts.Token);
            while (player.PendingCount > 0) await Task.Delay(40, cts.Token);
            await Task.Delay(120, cts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            item.IsPlaying = false;
            if (_current == item) { _current = null; _cts = null; }
        }
    }

    private static SpeechQueuePlayer Start(OutputMixer mixer, int sourceRate, float volume, string text, out SpeechSlot slot)
    {
        var player = new SpeechQueuePlayer(mixer.SampleRate, mixer.Channels, sourceRate) { Volume = volume };
        mixer.AddInput(player);
        slot = player.Enqueue(1, 0, text);
        mixer.Start();
        return player;
    }

    public static void Stop()
    {
        _cts?.Cancel();
        if (_current != null) _current.IsPlaying = false;
        _current = null;
        _cts = null;
    }
}
