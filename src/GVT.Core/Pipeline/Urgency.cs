using GVT.Core.Config;
using GVT.Core.Feedback;

namespace GVT.Core.Pipeline;

/// <summary>一句话说得多响、多快。LevelDb：有声部分的音量（dBFS）；Voiced：有声时长（秒）；Units：字数（汉字按字、英文按词）。</summary>
public readonly record struct SpeechEnergy(double LevelDb, double Voiced, int Units)
{
    /// <summary>每秒几个字；话太短时估不准，记 0。</summary>
    public double Rate => Voiced >= 0.5 && Units >= 3 ? Units / Voiced : 0;
}

/// <summary>
/// 语气跟着你走：判断按住说话的这句喊得急不急——和你最近说话比，明显更响，或者又响又快。
/// 只决定英文读得快一点、响一点（音色和内容都不变），判断在本机做，不花钱。
/// </summary>
public sealed class UrgencyMeter
{
    /// <summary>比平时响这么多分贝就算急。</summary>
    public const double LoudDb = 6;
    /// <summary>响一些（这么多分贝）、同时说得明显快，也算急。</summary>
    public const double RaisedDb = 3;
    public const double FastRatio = 1.2;
    /// <summary>急的时候语速乘以这个数、音量用这个值（默认 50）。用户听样品后选的。</summary>
    public const double UrgentRate = 1.15;
    public const int UrgentVolume = 70;

    private const int Keep = 40, Warmup = 6;
    private readonly object _lock = new();
    private readonly Queue<double> _levels = new(), _rates = new();

    public static SpeechEnergy Measure(IReadOnlyList<float> pcm16k, string text)
    {
        const int frame = 320; // 20 毫秒
        var db = new List<double>(pcm16k.Count / frame);
        for (int start = 0; start + frame <= pcm16k.Count; start += frame)
        {
            double sum = 0;
            for (int i = start; i < start + frame; i++) sum += pcm16k[i] * pcm16k[i];
            db.Add(10 * Math.Log10(sum / frame + 1e-10));
        }
        if (db.Count == 0) return new(-100, 0, 0);
        // 有声：比底噪（最安静的那一成）高 12 分贝，且不低于 -50
        var sorted = db.Order().ToList();
        double threshold = Math.Max(-50, sorted[sorted.Count / 10] + 12);
        var voiced = sorted.Where(d => d > threshold).ToList();
        // 整句一样响（按键期间一直在说、没有底噪段可比）时，按固定门槛取
        if (voiced.Count < sorted.Count / 5) voiced = sorted.Where(d => d > -50).ToList();
        if (voiced.Count == 0) return new(-100, 0, 0);
        return new(voiced[voiced.Count / 2], voiced.Count * frame / 16000.0, SessionReview.Tokens(text).Count);
    }

    /// <summary>这句和平时比急不急。样本还不够（刚开始的几句）一律当不急。</summary>
    public bool IsUrgent(SpeechEnergy s)
    {
        lock (_lock)
        {
            if (_levels.Count < Warmup || s.Voiced < 0.3) return false;
            double louder = s.LevelDb - Median(_levels);
            if (louder >= LoudDb) return true;
            return louder >= RaisedDb && s.Rate > 0 && _rates.Count >= Warmup && s.Rate >= Median(_rates) * FastRatio;
        }
    }

    /// <summary>说完一句，记进“平时”里。</summary>
    public void Learn(SpeechEnergy s)
    {
        if (s.Voiced < 0.3) return;
        lock (_lock)
        {
            _levels.Enqueue(s.LevelDb);
            if (s.Rate > 0) _rates.Enqueue(s.Rate);
            while (_levels.Count > Keep) _levels.Dequeue();
            while (_rates.Count > Keep) _rates.Dequeue();
        }
    }

    /// <summary>急的时候用的声音；不支持调语速的音色不变。</summary>
    public static TtsVoice Urgent(TtsVoice voice)
        => GVT.Core.Aliyun.Qwen3TtsSession.Handles(voice.Model)
            ? voice
            : voice with { Rate = Math.Min(2.0, voice.Rate * UrgentRate), Volume = UrgentVolume };

    private static double Median(Queue<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }
}
