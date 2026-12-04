using GVT.Core.Pipeline;

namespace GVT.Core.Speakers;

/// <summary>
/// 区分队友（试验）：所有队友的声音来自同一个虚拟声卡，没法从源头分开，所以在本机用声纹聚类：
/// 每句队友的话算一个声纹向量，和已有队友比，归给最像的那个或新建一个（A、B、C…）。
/// 声纹只在内存里，不上传、不落盘，每次点开始重新认识。
/// </summary>
public sealed class SpeakerTracker : IDisposable
{
    /// <summary>新建一个队友至少要这么长的语音（太短的话声纹不稳，和谁都不像时只显示“队友”）。</summary>
    public const double MinSecondsToCreate = 1.5;

    private readonly SpeakerEmbedder _embedder;

    public SpeakerTracker(string modelPath, float threshold)
    {
        _embedder = new SpeakerEmbedder(modelPath);
        Clusterer = new SpeakerClusterer(threshold);
    }

    public SpeakerClusterer Clusterer { get; }

    /// <summary>判断这句是哪个队友；太短、判断不了返回 null。出错也返回 null（不影响翻译）。</summary>
    public string? Identify(long utteranceId, float[] audio16k)
    {
        try
        {
            var e = _embedder.Embed(audio16k, out var voiced);
            if (e == null) return null;
            return Clusterer.Assign(utteranceId, e, canCreate: voiced >= MinSecondsToCreate).Speaker;
        }
        catch (Exception ex)
        {
            Log.Warn("区分队友失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>队友标签在本局的序号（A=0、B=1…），用来选颜色和音色。</summary>
    public static int IndexOf(string speaker) => speaker.Length == 1 && char.IsAsciiLetterUpper(speaker[0]) ? speaker[0] - 'A' : 0;

    public void Dispose() => _embedder.Dispose();
}
