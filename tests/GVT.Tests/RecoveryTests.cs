using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Pipeline;
using NAudio.Wave;

namespace GVT.Tests;

/// <summary>断网、Key 失效、设备拔掉之后的判断和自动恢复。</summary>
public class RecoveryTests
{
    [Theory]
    [InlineData("翻译请求失败 HTTP 401: {\"error\":{\"message\":\"Incorrect API key provided. \",\"code\":\"invalid_api_key\"}}", FailureKind.KeyInvalid)]
    [InlineData("翻译请求失败 HTTP 400: {\"error\":{\"message\":\"Access denied, please make sure your account is in good standing.\",\"code\":\"Arrearage\"}}", FailureKind.Arrears)]
    [InlineData("翻译请求失败 HTTP 403: {\"error\":{\"message\":\"The free tier of the model has been exhausted.\",\"code\":\"AllocationQuota.FreeTierOnly\"}}", FailureKind.FreeQuota)]
    [InlineData("翻译请求失败 HTTP 403: {\"error\":{\"message\":\"Access denied.\",\"code\":\"access_denied\"}}", FailureKind.NoAccess)]
    [InlineData("翻译请求失败 HTTP 429: {\"code\":\"Throttling.RateQuota\"}", FailureKind.RateLimit)]
    [InlineData("翻译请求失败 HTTP 500: {\"code\":\"InternalError\"}", FailureKind.Other)]
    [InlineData("看不懂的返回", FailureKind.Other)]
    public void Classify_ByServiceMessage(string message, FailureKind expected)
        => Assert.Equal(expected, ServiceFailure.Classify(new DashScopeException(message)));

    [Fact]
    public void Classify_ByExceptionType()
    {
        Assert.Equal(FailureKind.Network, ServiceFailure.Classify(new HttpRequestException("x", new SocketException((int)SocketError.HostNotFound))));
        Assert.Equal(FailureKind.KeyInvalid, ServiceFailure.Classify(new HttpRequestException("x", null, HttpStatusCode.Unauthorized)));
        Assert.Equal(FailureKind.KeyInvalid, ServiceFailure.Classify(new WebSocketException("The server returned status code '401' when status code '101' was expected.")));
        Assert.Equal(FailureKind.Network, ServiceFailure.Classify(new AggregateException(new WebSocketException("Unable to connect to the remote server"))));
        Assert.Equal(FailureKind.Timeout, ServiceFailure.Classify(new TimeoutException()));
        Assert.Equal(FailureKind.Timeout, ServiceFailure.Classify(new TaskCanceledException()));
    }

    private static async Task Until(Func<bool> ok)
    {
        for (int i = 0; i < 400 && !ok(); i++) await Task.Delay(5);
        Assert.True(ok());
    }

    [Fact]
    public async Task Connection_GoesOfflineOnce_AndComesBackByItself()
    {
        int probes = 0, changes = 0;
        var net = FailureKind.Network;
        using var m = new ConnectionMonitor(_ => { Interlocked.Increment(ref probes); return Task.FromResult(net); }, TimeSpan.FromMilliseconds(10));
        m.Changed += () => Interlocked.Increment(ref changes);
        for (int i = 0; i < 5; i++) Assert.Equal(FailureKind.Network, m.Report("发送", new SocketException()));
        await Until(() => m.Offline && probes >= 3);
        Assert.Equal(1, changes);
        net = FailureKind.None;
        await Until(() => !m.Offline && changes == 2);
        int after = probes;
        await Task.Delay(50);
        Assert.Equal(after, probes); // 通了就不再试
    }

    [Fact]
    public async Task Connection_OneSlowSentence_IsNotOffline()
    {
        int probes = 0, changes = 0;
        using var m = new ConnectionMonitor(_ => { Interlocked.Increment(ref probes); return Task.FromResult(FailureKind.None); });
        m.Changed += () => changes++;
        m.Report("接收", new TimeoutException());
        await Until(() => probes == 1);
        await Task.Delay(20);
        Assert.False(m.Offline);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Connection_KeyProblem_StaysUntilThatChannelSucceeds()
    {
        using var m = new ConnectionMonitor(_ => throw new InvalidOperationException("不该试连接"));
        m.Report("发送", new DashScopeException("HTTP 400: Arrearage"));
        Assert.Equal(FailureKind.Arrears, m.Blocked);
        Assert.False(m.Offline);
        m.ReportOk("接收");
        Assert.Equal(FailureKind.Arrears, m.Blocked);
        m.ReportOk("发送");
        Assert.Equal(FailureKind.None, m.Blocked);
    }

    [Fact]
    public void Device_QuickReopen_IsSilent()
    {
        using var r = new DeviceRecovery(useTimer: false);
        var log = new List<string>();
        r.Lost += s => log.Add("lost " + s.Name);
        r.Recovered += (s, told) => log.Add($"back {s.Name} {told}");
        var slot = r.Add("麦克风", isSend: true, () => true);
        r.MarkLost(slot);
        Assert.True(r.IsDown(true));
        Assert.False(r.IsDown(false));
        r.Tick();
        Assert.False(r.IsDown(true));
        Assert.Equal(["back 麦克风 False"], log);
    }

    [Fact]
    public void Device_Unplugged_TellsOnce_RetriesUntilBack()
    {
        using var r = new DeviceRecovery(useTimer: false);
        var log = new List<string>();
        r.Lost += s => log.Add("lost");
        r.Recovered += (_, told) => log.Add("back " + told);
        int n = 0;
        var slot = r.Add("耳机", isSend: false, () => ++n switch { < 3 => false, 3 => throw new IOException("设备正忙"), _ => true });
        r.MarkLost(slot);
        for (int i = 0; i < 6; i++) r.Tick();
        Assert.Equal(["lost", "back True"], log);
        Assert.Equal(4, n);
        Assert.False(r.IsDown(false));
    }

    [Fact]
    public void Device_DiesAgainWhileReopening_IsStillDown()
    {
        using var r = new DeviceRecovery(useTimer: false);
        DeviceRecovery.Slot slot = null!;
        int n = 0;
        slot = r.Add("耳机", isSend: false, () => { if (++n == 1) r.MarkLost(slot); return true; });
        r.MarkLost(slot);
        r.Tick();
        Assert.True(r.IsDown(false));
        r.Tick();
        Assert.False(r.IsDown(false));
    }

    [Fact]
    public void FindAgain_ByIdThenUniqueName_NeverAnotherDevice()
    {
        (string, string)[] d = [("{1}", "麦克风 (USB A)"), ("{2}", "耳机 (USB B)"), ("{3}", "耳机 (USB C)"), ("{4}", "耳机 (USB C)")];
        Assert.Equal(1, DeviceCatalog.MatchAgain(d, "{2}", "随便"));
        Assert.Equal(0, DeviceCatalog.MatchAgain(d, "{9}", "麦克风 (USB A)")); // 换了 USB 口
        Assert.Equal(-1, DeviceCatalog.MatchAgain(d, "{9}", "耳机 (USB C)")); // 同名两个，不猜
        Assert.Equal(-1, DeviceCatalog.MatchAgain(d, "{9}", "耳机"));
    }

    private sealed class Constant(int rate, int channels, float[] frame) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
        public int Read(float[] b, int o, int n) { for (int i = 0; i < n; i++) b[o + i] = frame[i % channels]; return n; }
    }

    [Fact]
    public void Mixer_AdaptsFormat_WhenDeviceComesBackDifferent()
    {
        var src = new Constant(48000, 2, [0.2f, 0.4f]);
        Assert.Same(src, OutputMixer.Adapt(src, 48000, 2));

        var eight = OutputMixer.Adapt(src, 44100, 8);
        Assert.Equal(44100, eight.WaveFormat.SampleRate);
        Assert.Equal(8, eight.WaveFormat.Channels);
        var buf = new float[44100 / 10 * 8];
        Assert.Equal(buf.Length, eight.Read(buf, 0, buf.Length));
        Assert.Equal(0.2f, buf[^8], 2);
        Assert.Equal(0.4f, buf[^7], 2);
        Assert.Equal(0f, buf[^6], 2);

        var mono = OutputMixer.Adapt(src, 48000, 1);
        var one = new float[480];
        Assert.Equal(480, mono.Read(one, 0, 480));
        Assert.Equal(0.3f, one[100], 3);
    }
}

/// <summary>开始前检查的归并规则、试音的判断。</summary>
public class StartCheckTests
{
    [Fact]
    public void Summarize_WholeAccountProblems_ShowOnce_AndBlock()
    {
        var p = GVT.Core.Setup.ServiceCheck.Summarize([("翻译", FailureKind.Arrears, ""), ("英文译音", FailureKind.Arrears, ""), ("中文播报", FailureKind.Other, "x")]);
        var only = Assert.Single(p);
        Assert.True(only.Blocking);
        Assert.Equal("", only.What);
    }

    [Fact]
    public void Summarize_OneStep_CanStillStart()
    {
        var p = GVT.Core.Setup.ServiceCheck.Summarize([("翻译", FailureKind.None, ""), ("英文译音", FailureKind.Other, "voice not found"), ("中文播报", FailureKind.FreeQuota, ""), ("识别", FailureKind.RateLimit, "")]);
        Assert.Equal(2, p.Count);
        Assert.All(p, x => Assert.False(x.Blocking));
        Assert.Contains(p, x => x.Title.Contains("中文播报"));
        Assert.Contains(p, x => x.Detail.Contains("voice not found"));
        Assert.Empty(GVT.Core.Setup.ServiceCheck.Summarize([("翻译", FailureKind.None, "")]));
    }

    [Fact]
    public void LevelJudge_NeedsSustainedSound()
    {
        var j = new GVT.Core.Setup.LevelJudge();
        for (int i = 0; i < 100; i++) j.Push(-70);
        j.Push(-5); // 碰了一下桌子
        Assert.Equal(GVT.Core.Setup.LevelVerdict.Silent, j.Verdict);
        for (int i = 0; i < 20; i++) j.Push(-45);
        Assert.Equal(GVT.Core.Setup.LevelVerdict.Quiet, j.Verdict);
        for (int i = 0; i < 8; i++) j.Push(-20);
        Assert.Equal(GVT.Core.Setup.LevelVerdict.Good, j.Verdict);
    }

    [Fact]
    public void OtherEnd_OfVirtualCables()
    {
        Assert.Equal("CABLE Output (VB-Audio Virtual Cable)", GVT.Core.Setup.SoundCheck.OtherEnd("CABLE Input (VB-Audio Virtual Cable)", true));
        Assert.Equal("Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)", GVT.Core.Setup.SoundCheck.OtherEnd("Hi-Fi Cable Output (VB-Audio Hi-Fi Cable)", false));
        Assert.Null(GVT.Core.Setup.SoundCheck.OtherEnd("Voicemeeter Input", true));
        Assert.InRange(GVT.Core.Setup.SoundCheck.Chime(48000).Max(), 0.1f, 0.3f);
    }
}
