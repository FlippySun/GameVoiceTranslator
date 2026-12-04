namespace GVT.Core.Speakers;

/// <summary>
/// 在线说话人聚类：每来一句队友的话，和已有的每个队友的平均声纹比相似度，
/// 足够像就归给最像的那个，否则新建一个队友（A、B、C…，每局最多 MaxSpeakers 个）。
/// 用户可以手动把某句改到别的队友、或者合并两个队友，之后的判断按改过的结果来。线程安全。
/// </summary>
public sealed class SpeakerClusterer
{
    private readonly object _lock = new();
    private readonly Dictionary<long, (float[] Emb, string Speaker)> _utterances = new();
    private readonly List<string> _speakers = new();

    public SpeakerClusterer(float threshold, int maxSpeakers = 6)
    {
        Threshold = threshold;
        MaxSpeakers = maxSpeakers;
    }

    /// <summary>和某个队友的平均声纹相似度不低于它，才算同一个人。</summary>
    public float Threshold { get; set; }
    public int MaxSpeakers { get; }

    public IReadOnlyList<string> Speakers { get { lock (_lock) return _speakers.ToList(); } }

    public static string LabelFor(int index) => index < 26 ? ((char)('A' + index)).ToString() : "Z" + (index - 25);

    /// <summary>
    /// 判断这句话是哪个队友，返回队友标签和相似度（新建的队友相似度为 0）。
    /// canCreate = false（这句太短，声纹不稳）时不新建队友：和谁都不够像就返回 null（只显示“队友”）。
    /// </summary>
    public (string? Speaker, float Similarity) Assign(long utteranceId, float[] embedding, bool canCreate = true)
    {
        lock (_lock)
        {
            string? best = null;
            float bestSim = float.MinValue;
            foreach (var s in _speakers)
            {
                var c = CentroidLocked(s);
                if (c == null) continue;
                var sim = SpeakerEmbedder.Cosine(c, embedding);
                if (sim > bestSim) { bestSim = sim; best = s; }
            }
            if (best != null && (bestSim >= Threshold || _speakers.Count >= MaxSpeakers))
            {
                _utterances[utteranceId] = (embedding, best);
                return (best, bestSim);
            }
            if (!canCreate) return (null, best == null ? 0 : bestSim);
            var label = NextLabelLocked();
            _speakers.Add(label);
            _utterances[utteranceId] = (embedding, label);
            return (label, 0);
        }
    }

    /// <summary>手动把一句改到另一个队友；speaker 为空表示新建一个队友。返回改到的标签（这句没有声纹时返回 null）。</summary>
    public string? Reassign(long utteranceId, string? speaker)
    {
        lock (_lock)
        {
            if (!_utterances.TryGetValue(utteranceId, out var u)) return null;
            if (string.IsNullOrEmpty(speaker))
            {
                speaker = NextLabelLocked();
                _speakers.Add(speaker);
            }
            else if (!_speakers.Contains(speaker)) _speakers.Add(speaker);
            _utterances[utteranceId] = (u.Emb, speaker);
            RemoveEmptyLocked();
            return speaker;
        }
    }

    /// <summary>把队友 from 合并进 into（以后两人的话都算 into 的）。</summary>
    public void Merge(string from, string into)
    {
        lock (_lock)
        {
            if (from == into || !_speakers.Contains(into)) return;
            foreach (var id in _utterances.Where(kv => kv.Value.Speaker == from).Select(kv => kv.Key).ToList())
                _utterances[id] = (_utterances[id].Emb, into);
            _speakers.Remove(from);
        }
    }

    public string? SpeakerOf(long utteranceId)
    {
        lock (_lock) return _utterances.TryGetValue(utteranceId, out var u) ? u.Speaker : null;
    }

    private float[]? CentroidLocked(string speaker)
    {
        float[]? sum = null;
        foreach (var (emb, s) in _utterances.Values)
        {
            if (s != speaker) continue;
            sum ??= new float[emb.Length];
            for (int i = 0; i < emb.Length; i++) sum[i] += emb[i];
        }
        return sum == null ? null : SpeakerEmbedder.Normalize(sum);
    }

    private string NextLabelLocked()
    {
        for (int i = 0; ; i++)
        {
            var l = LabelFor(i);
            if (!_speakers.Contains(l)) return l;
        }
    }

    private void RemoveEmptyLocked() => _speakers.RemoveAll(s => !_utterances.Values.Any(u => u.Speaker == s));
}
