using System.Text.Json;
using GVT.Core.Config;

namespace GVT.Core.Feedback;

public enum ReviewVerdict { None, Right, Wrong, Unclear }

/// <summary>复盘里听过的一段录音：识别得对不对、实际说的是什么。</summary>
public sealed class ReviewMark
{
    /// <summary>录音文件名（不带目录）。</summary>
    public string File { get; set; } = "";
    public string Session { get; set; } = "";
    public string Channel { get; set; } = "";
    public long Id { get; set; }
    public DateTime Time { get; set; }
    public ReviewVerdict Verdict { get; set; }
    /// <summary>当时实时识别出来的文字。</summary>
    public string Recognized { get; set; } = "";
    /// <summary>复盘时离线识别出来的文字。</summary>
    public string Offline { get; set; } = "";
    /// <summary>实际说的话（判“对”时就是实时识别的文字；听不清时为空）。</summary>
    public string Reference { get; set; } = "";
}

/// <summary>判定结果保存在配置目录 feedback\review.jsonl，每行一条；同一段录音只保留最后一次判定。</summary>
public sealed class ReviewStore
{
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions LineJson = new(AppConfig.JsonOptions) { WriteIndented = false };

    public ReviewStore(string feedbackDir) => FilePath = Path.Combine(feedbackDir, "review.jsonl");

    public string FilePath { get; }

    /// <summary>录音文件名 → 判定。</summary>
    public Dictionary<string, ReviewMark> LoadAll()
    {
        lock (_lock)
        {
            var marks = new Dictionary<string, ReviewMark>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(FilePath)) return marks;
            foreach (var line in File.ReadLines(FilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try { if (JsonSerializer.Deserialize<ReviewMark>(line, LineJson) is { File.Length: > 0 } m) marks[m.File] = m; }
                catch (JsonException) { }
            }
            return marks;
        }
    }

    public void Save(ReviewMark mark)
    {
        lock (_lock)
        {
            var all = LoadAll();
            all[mark.File] = mark;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, all.Values.OrderBy(m => m.Time).Select(m => JsonSerializer.Serialize(m, LineJson)));
        }
    }
}
