using GVT.Core.Audio;
using GVT.Core.Config;

namespace GVT.Tests;

public class AudioTests
{
    private static float[] Sine(double freq, int rate, int samples, int channels = 1, float amp = 0.5f)
    {
        var s = new float[samples * channels];
        for (int i = 0; i < samples; i++)
            for (int c = 0; c < channels; c++)
                s[i * channels + c] = amp * (float)Math.Sin(2 * Math.PI * freq * i / rate);
        return s;
    }

    private static int ZeroCrossings(float[] s)
    {
        int z = 0;
        for (int i = 1; i < s.Length; i++) if (s[i - 1] < 0 != s[i] < 0) z++;
        return z;
    }

    [Fact]
    public void Resampler_KeepsFrequencyAndLength_AcrossChunks()
    {
        var input = Sine(440, 48000, 48000);
        var rs = new LinearResampler(48000, 16000, 1);
        var output = new List<float>();
        for (int off = 0; off < input.Length; off += 480) // 10ms 块
            output.AddRange(rs.Process(input.AsSpan(off, Math.Min(480, input.Length - off))));

        Assert.InRange(output.Count, 15990, 16010);
        Assert.InRange(ZeroCrossings(output.ToArray()), 875, 885); // 440 Hz × 2 次/周期
    }

    [Fact]
    public void Downmixer_StereoToMono16k_AndReportsPan()
    {
        // 只有右声道有声音
        var stereo = new float[48000 * 2];
        var mono = Sine(1000, 48000, 48000);
        for (int i = 0; i < 48000; i++) stereo[2 * i + 1] = mono[i];

        var dm = new MonoDownmixer(48000, 2);
        var outList = new List<float>();
        float pan = 0;
        for (int off = 0; off < stereo.Length; off += 960)
            outList.AddRange(dm.Process(stereo.AsSpan(off, 960), out pan));

        Assert.InRange(outList.Count, 15990, 16010);
        Assert.True(pan > 0.9f, $"pan={pan}");
        Assert.InRange(ZeroCrossings(outList.ToArray()), 1990, 2010);
    }

    [Fact]
    public void Downmixer_FiltersContentAboveNyquist()
    {
        // 12 kHz 在 16 kHz 采样下会混叠，低通后应基本消失
        var dm = new MonoDownmixer(48000, 1);
        var outp = dm.Process(Sine(12000, 48000, 48000), out _);
        Assert.True(PcmConvert.RmsDb(outp.AsSpan(2000)) < -30, $"rms={PcmConvert.RmsDb(outp.AsSpan(2000))}");
    }

    [Fact]
    public void Pcm16_RoundTrip()
    {
        var f = new[] { 0f, 0.5f, -0.5f, 0.999f, -1f };
        var back = PcmConvert.Pcm16ToFloat(PcmConvert.FloatToPcm16(f));
        for (int i = 0; i < f.Length; i++) Assert.Equal(f[i], back[i], 3);
    }

    private static SpeechQueuePlayer NewPlayer(Func<DateTime>? clock = null)
        => new(16000, 1, 16000) { SynchronousEvents = true, Clock = clock ?? (() => DateTime.UtcNow) };

    private static float[] Const(float v, int n) => Enumerable.Repeat(v, n).ToArray();

    private static float[] ReadN(SpeechQueuePlayer p, int n)
    {
        var buf = new float[n];
        p.Read(buf, 0, n);
        return buf;
    }

    [Fact]
    public void Player_PlaysInCreationOrder_EvenIfLaterSlotIsReadyFirst()
    {
        var p = NewPlayer();
        var s1 = p.Enqueue(1, 0);
        var s2 = p.Enqueue(2, 0);
        p.Append(s2, Const(0.2f, 100));
        p.Complete(s2);

        Assert.All(ReadN(p, 100), v => Assert.Equal(0f, v)); // 第一句还没好：等待，不跳过

        p.Append(s1, Const(0.1f, 100));
        p.Complete(s1);
        var out1 = ReadN(p, 200);
        Assert.All(out1.Take(100), v => Assert.Equal(0.1f, v, 4));
        Assert.All(out1.Skip(100), v => Assert.Equal(0.2f, v, 4));
    }

    [Fact]
    public void Player_CancelBelowEpoch_StopsCurrentAndQueued_AndIgnoresLateAudio()
    {
        var p = NewPlayer();
        var ended = new List<string>();
        p.SlotEnded += s => ended.Add($"{s.Id}:{s.EndReason}");
        var s1 = p.Enqueue(1, 0);
        var s2 = p.Enqueue(2, 0);
        var s3 = p.Enqueue(3, 1);
        p.Append(s1, Const(0.1f, 1000));
        ReadN(p, 100); // 第一句已经开始播

        p.CancelBelowEpoch(1, "取消");
        p.Append(s2, Const(0.2f, 100)); // 迟到的音频
        p.Append(s3, Const(0.3f, 50));
        p.Complete(s3);

        var o = ReadN(p, 100);
        Assert.All(o.Take(50), v => Assert.Equal(0.3f, v, 4));
        Assert.All(o.Skip(50), v => Assert.Equal(0f, v));
        Assert.Contains("1:取消", ended);
        Assert.Contains("2:取消", ended);
        Assert.Contains("3:done", ended);
    }

    [Fact]
    public void Player_DropsStaleSlotThatNeverStarted()
    {
        var now = DateTime.UtcNow;
        var p = NewPlayer(() => now);
        p.MaxSlotAgeSeconds = 5;
        string? reason = null;
        p.SlotEnded += s => reason = s.EndReason;
        var s1 = p.Enqueue(1, 0);
        now = now.AddSeconds(6);
        p.Append(s1, Const(0.5f, 100));
        Assert.All(ReadN(p, 100), v => Assert.Equal(0f, v));
        Assert.Equal("stale", reason);
    }

    [Fact]
    public void Player_TimeSpentPausedDoesNotExpireQueuedSpeech()
    {
        // 2026-12-23：发出译音后紧接着按住原声 28 秒，这句被当成“排队太久”丢掉了
        var now = DateTime.UtcNow;
        var p = NewPlayer(() => now);
        p.MaxSlotAgeSeconds = 10;
        p.KeepQueuedWhilePaused = true;
        string? reason = null;
        p.SlotEnded += s => reason = s.EndReason;
        var s1 = p.Enqueue(1, 0);
        p.Append(s1, Const(0.4f, 100));
        p.Complete(s1);
        p.Paused = true;
        now = now.AddSeconds(28);
        ReadN(p, 100);
        p.Paused = false;
        Assert.All(ReadN(p, 100), v => Assert.Equal(0.4f, v, 4));
        ReadN(p, 100);
        Assert.Equal("done", reason);
    }

    [Fact]
    public void Player_PausedOutputsSilenceAndKeepsAudio()
    {
        var p = NewPlayer();
        var s = p.Enqueue(1, 0);
        p.Append(s, Const(0.4f, 100));
        p.Complete(s);
        p.Paused = true;
        Assert.All(ReadN(p, 100), v => Assert.Equal(0f, v));
        p.Paused = false;
        Assert.All(ReadN(p, 100), v => Assert.Equal(0.4f, v, 4));
    }

    [Fact]
    public void Player_StereoPanLeansToSide()
    {
        var p = new SpeechQueuePlayer(16000, 2, 16000) { SynchronousEvents = true };
        var s = p.Enqueue(1, 0, pan: 0.8f);
        p.Append(s, Const(0.5f, 10));
        p.Complete(s);
        var buf = new float[20];
        p.Read(buf, 0, 20);
        Assert.True(buf[1] > buf[0] * 3, $"L={buf[0]} R={buf[1]}");
    }

    [Fact]
    public void Passthrough_CapsLatency()
    {
        var pt = new PassthroughProvider(48000, 2) { MaxBufferMs = 100, PrefillMs = 0, TargetGain = 1 };
        pt.Write(Sine(500, 48000, 48000, 2), 2, 48000); // 一次写 1 秒
        var buf = new float[48000 * 2];
        pt.Read(buf, 0, buf.Length);
        int nonZero = buf.Count(v => Math.Abs(v) > 1e-4);
        Assert.InRange(nonZero, 1, 48000 * 2 * 110 / 1000); // 最多保留约 100 ms
    }

    private sealed class FakeVad(float[] probs) : IVoiceDetector
    {
        private int _i;
        public string Name => "fake";
        public float Process(ReadOnlySpan<float> frame) => _i < probs.Length ? probs[_i++] : 0f;
        public void Reset() { }
        public void Dispose() { }
    }

    [Fact]
    public void Segmenter_DetectsStartWithPreRoll_AndEndAfterSilence()
    {
        // 帧 = 32ms。10 帧静音，20 帧语音，20 帧静音
        var probs = Enumerable.Repeat(0f, 10).Concat(Enumerable.Repeat(0.9f, 20)).Concat(Enumerable.Repeat(0f, 20)).ToArray();
        var cfg = new VadConfig { MinSpeechMs = 96, EndSilenceMs = 320, PreRollMs = 192 };
        var seg = new VadSegmenter(new FakeVad(probs), cfg);
        int starts = 0, ends = 0, preRollLen = 0;
        seg.SpeechStart += pre => { starts++; preRollLen = pre.Length; };
        seg.SpeechEnd += () => ends++;
        seg.Push(new float[512 * probs.Length]);
        Assert.Equal(1, starts);
        Assert.Equal(1, ends);
        Assert.Equal(512 * (6 + 3), preRollLen); // 6 帧预缓冲 + 3 帧确认段
    }

    [Fact]
    public void Silero_LoadsAndReturnsLowProbabilityForSilence()
    {
        var path = Path.Combine(FindRepoRoot(), "models", "silero_vad.onnx");
        if (!File.Exists(path)) return;
        using var vad = new SileroVad(path);
        float p = 0;
        for (int i = 0; i < 20; i++) p = vad.Process(new float[512]);
        Assert.InRange(p, 0f, 0.2f);
    }

    internal static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "GameVoiceTranslator.sln"))) d = d.Parent;
        return d?.FullName ?? AppContext.BaseDirectory;
    }
}

public class RawVoiceTests
{
    [Fact]
    public void Passthrough_SilentAtZeroGain_AudibleWhenRaised()
    {
        var p = new GVT.Core.Audio.PassthroughProvider(16000, 1, initialGain: 0f) { PrefillMs = 0 };
        var tone = Enumerable.Range(0, 1600).Select(i => 0.5f * MathF.Sin(i * 0.2f)).ToArray();
        p.Write(tone, 1, 16000);
        var buf = new float[1600];
        p.Read(buf, 0, buf.Length);
        Assert.True(buf.Max(Math.Abs) < 1e-3f);           // 音量 0：没按键时虚拟麦克风里没有原声
        p.TargetGain = 1;
        p.Write(tone, 1, 16000);
        p.Write(tone, 1, 16000);
        p.Read(buf, 0, buf.Length);
        Assert.True(buf.Take(10).Max(Math.Abs) < 0.1f);    // 淡入：开头不会突然很响
        Assert.True(buf.Skip(1200).Max(Math.Abs) > 0.3f);
    }

    [Fact]
    public void Leveler_KeepsQuietSentenceEndUp()
    {
        // 长句越说越轻：后半句比开头低 14 dB，处理后应该只差几 dB，否则游戏的开放麦克风收不到
        var leveler = new GVT.Core.Audio.VoiceLeveler();
        float[] Tone(float amp) => Enumerable.Range(0, 16000).Select(i => amp * MathF.Sin(i * 0.2f)).ToArray();
        float Rms(float[] x) => MathF.Sqrt(x.Skip(4000).Average(v => v * v));
        float speech = 0.05f, match = 3f;
        var loud = leveler.Process(Tone(0.07f), 1, 16000, speech, match);
        var quiet = leveler.Process(Tone(0.014f), 1, 16000, speech, match);
        Assert.InRange(Rms(loud), speech * match * 0.7f, speech * match * 1.4f);
        Assert.True(Rms(quiet) > Rms(loud) * 0.6f);
    }

    [Fact]
    public void Leveler_DoesNotPumpUpNoiseFloor()
    {
        var leveler = new GVT.Core.Audio.VoiceLeveler();
        var noise = Enumerable.Range(0, 16000).Select(i => 0.001f * MathF.Sin(i * 0.2f)).ToArray();
        var output = leveler.Process(noise, 1, 16000, speechRms: 0.05f, match: 3f);
        Assert.True(output.Max(Math.Abs) < 0.001f * 3f * 1.5f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.2f)]
    [InlineData(1f)]
    [InlineData(2f)]
    public void RawMatch_FollowsTheVolumeSlider(float volume)
    {
        float RawMatch(float tts, float mic) => GVT.Core.Pipeline.Engine.RawMatch(tts, mic, volume);
        Assert.Equal(3f * volume, RawMatch(0.09f, 0.03f), 3);  // 先对齐译音，再乘音量
        Assert.Equal(10f * volume, RawMatch(0.5f, 0.001f), 3); // 对齐倍数顶到上下限时，音量照样起作用
        Assert.Equal(0.5f * volume, RawMatch(0.01f, 0.5f), 3);
    }

    [Fact]
    public void BoostedVolume_DoesNotClip()
    {
        var loud = Enumerable.Repeat(0.9f, 160).ToArray();
        var buf = new float[160];

        var player = new GVT.Core.Audio.SpeechQueuePlayer(16000, 1, 16000) { Volume = 2f };
        var slot = player.Enqueue(1, 0);
        player.Append(slot, loud);
        player.Complete(slot);
        player.Read(buf, 0, buf.Length);
        Assert.InRange(buf.Max(), 0.9f, 1f);

        var pass = new GVT.Core.Audio.PassthroughProvider(16000, 1, initialGain: 2f) { PrefillMs = 0 };
        pass.Write(loud, 1, 16000);
        pass.Read(buf, 0, buf.Length);
        Assert.InRange(buf.Max(), 0.9f, 1f);
    }

    [Fact]
    public void VolumeSettings_StayInRange()
    {
        var cfg = new GVT.Core.Config.AppConfig();
        cfg.Send.OutputVolume = 5f;
        cfg.Receive.TranslationVolume = -1f;
        Assert.Equal(2f, cfg.Send.OutputVolume);
        Assert.Equal(0f, cfg.Receive.TranslationVolume);
    }

    [Fact]
    public void NewHotkeyDefault_YieldsToExistingBinding()
    {
        var h = new GVT.Core.Config.HotkeyConfig { CancelSentence = "XButton1" };
        h.ResolveNewDefaults();
        Assert.Equal("", h.HoldRawVoice);
        var d = new GVT.Core.Config.HotkeyConfig();
        d.ResolveNewDefaults();
        Assert.Equal("XButton1", d.HoldRawVoice);
    }
}
