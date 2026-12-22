using GVT.Core.Audio;

namespace GVT.Core.Setup;

public enum LevelVerdict { Silent, Quiet, Good }

/// <summary>试音时判断有没有声音：要累计响够一小会儿才算，碰一下桌子的“咔”一声不算。每 50 毫秒喂一次当前音量。</summary>
public sealed class LevelJudge(float goodDb = -35f, float quietDb = -50f, int needTicks = 8)
{
    private int _good, _any;

    public void Push(float db)
    {
        if (db >= goodDb) _good++;
        if (db >= quietDb) _any++;
    }

    public LevelVerdict Verdict => _good >= needTicks ? LevelVerdict.Good : _any >= needTicks * 2 ? LevelVerdict.Quiet : LevelVerdict.Silent;
}

public static class SoundCheck
{
    /// <summary>虚拟声卡一端的名字换成另一端：放进 CABLE Input 的声音从 CABLE Output 出来。不认识的虚拟声卡返回 null。</summary>
    public static string? OtherEnd(string deviceName, bool wantCapture)
    {
        if (deviceName.Contains("Hi-Fi Cable", StringComparison.OrdinalIgnoreCase))
            return wantCapture ? EnvironmentCheck.RecvCableCapture : EnvironmentCheck.RecvCableRender;
        if (deviceName.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase))
            return wantCapture ? EnvironmentCheck.SendCableCapture : EnvironmentCheck.SendCableRender;
        return null;
    }

    /// <summary>三个音的提示音，约 0.9 秒，音量不大。</summary>
    public static float[] Chime(int rate)
    {
        double[] notes = [523.25, 659.25, 783.99];
        int each = (int)(rate * 0.3);
        var pcm = new float[each * notes.Length];
        for (int n = 0; n < notes.Length; n++)
            for (int i = 0; i < each; i++)
            {
                double t = i / (double)rate;
                double env = Math.Min(1, t / 0.01) * Math.Exp(-t * 5) * Math.Min(1, (each - i) / (rate * 0.02));
                pcm[n * each + i] = (float)(0.25 * env * Math.Sin(2 * Math.PI * notes[n] * t));
            }
        return pcm;
    }
}
