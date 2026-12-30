using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;

namespace GVT.App;

/// <summary>在自己的耳机里试听音色（不会发给队友）。</summary>
public static class VoicePreview
{
    private static CancellationTokenSource? _current;

    public const string EnglishSample = "Yo, two on the left, second floor. Don't push yet, wait for me.";
    public const string ChineseSample = "左边二楼有两个人，先别冲，等我一下。";

    /// <summary>试听、设计音色时读的一句报点。</summary>
    public static string SampleFor(string language) => language switch
    {
        "zh" => ChineseSample,
        "ja" => "左の二階に二人いる。まだ突っ込まないで、ちょっと待って。",
        "ko" => "왼쪽 2층에 두 명 있어. 아직 들어가지 마, 잠깐만 기다려.",
        "ru" => "На втором этаже слева двое. Пока не заходи, подожди немного.",
        _ => EnglishSample,
    };

    public static async Task PlayAsync(AppConfig cfg, string apiKey, TtsVoice voice, string text)
    {
        _current?.Cancel();
        var cts = new CancellationTokenSource();
        _current = cts;

        using var mixer = new OutputMixer(DeviceCatalog.FindRender(cfg.Receive.HeadphoneDevice));
        var player = new SpeechQueuePlayer(mixer.SampleRate, mixer.Channels, cfg.DashScope.TtsSampleRate);
        mixer.AddInput(player);
        mixer.Start();
        var slot = player.Enqueue(1, 0, text);
        ITtsSession session = Qwen3TtsSession.Handles(voice.Model) ? new Qwen3TtsSession(cfg.DashScope, apiKey, voice) : CosyVoiceSession.Prepare(cfg.DashScope, apiKey, voice);
        await using (var tts = session)
        {
            await tts.SpeakAsync(text, pcm => player.Append(slot, pcm), cts.Token);
        }
        player.Complete(slot);
        // 等播放完
        while (player.PendingCount > 0 && !cts.IsCancellationRequested) await Task.Delay(50);
        await Task.Delay(150);
    }

    public static void Stop() => _current?.Cancel();
}
