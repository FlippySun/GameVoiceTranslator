using System.Globalization;
using System.Text;
using GVT.Core.Audio;
using GVT.Core.Pipeline;

namespace GVT.Core.Feedback;

/// <summary>历史记录里的一局：logs\latency-yyyyMMdd-HHmmss.csv 一个文件就是一局。</summary>
public sealed record HistorySession(string Session, string FilePath, DateTime Start, DateTime End, int Total, int Done);

/// <summary>历史记录里的一句。</summary>
public sealed record HistoryRow(DateTime Time, LatencyRecord Record);

/// <summary>
/// 读以前各局的翻译记录（延迟表里每句都有原文和译文），用来在对话记录里重新打开、反馈纠错。
/// 对应的录音在 logs\utterances（开了“保存识别音频”才有），文件名是保存时刻-方向-句子编号。
/// </summary>
public static class HistoryLog
{
    private const string Prefix = "latency-";

    /// <summary>最近的若干局（新的在前）。没有一句有内容的局不列出。</summary>
    public static List<HistorySession> ListSessions(string logDir, int max = 30)
    {
        var list = new List<HistorySession>();
        if (!Directory.Exists(logDir)) return list;
        var files = Directory.EnumerateFiles(logDir, Prefix + "*.csv")
            .Select(f => (Path: f, Start: ParseStamp(Path.GetFileNameWithoutExtension(f)[Prefix.Length..])))
            .Where(x => x.Start != null)
            .OrderByDescending(x => x.Start);
        foreach (var (path, start) in files)
        {
            List<HistoryRow> rows;
            try { rows = Load(path); } catch (IOException) { continue; }
            if (rows.Count == 0) continue;
            list.Add(new HistorySession(start!.Value.ToString("yyyyMMdd-HHmmss"), path, start.Value, rows[^1].Time,
                rows.Count, rows.Count(r => r.Record.Outcome == "done")));
            if (list.Count >= max) break;
        }
        return list;
    }

    /// <summary>读一局的记录。识别结果为空（没听到话）的行不要。</summary>
    public static List<HistoryRow> Load(string path)
    {
        var start = ParseStamp(Path.GetFileNameWithoutExtension(path).Replace(Prefix, "")) ?? File.GetCreationTime(path);
        var rows = new List<HistoryRow>();
        var day = start.Date;
        TimeSpan last = start.TimeOfDay - TimeSpan.FromMinutes(1);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        bool header = true;
        while (reader.ReadLine() is { } line)
        {
            if (header) { header = false; continue; }
            var f = SplitCsv(line);
            if (f.Count < 11) continue;
            if (!TimeSpan.TryParseExact(f[0], @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var tod)) continue;
            if (tod < last - TimeSpan.FromHours(1)) day = day.AddDays(1); // 跨过午夜
            last = tod;
            if (!long.TryParse(f[2], out var id)) continue;
            var r = new LatencyRecord
            {
                Channel = f[1],
                Id = id,
                AudioSeconds = Num(f[3]) ?? 0,
                EndToAsrMs = Num(f[4]),
                EndToMtMs = Num(f[5]),
                EndToTtsFirstMs = Num(f[6]),
                EndToPlayMs = Num(f[7]),
                Outcome = f[8],
                Source = f[9],
                Translation = f[10],
                Languages = f.Count > 15 ? f[15] : "",
            };
            if (r.Channel is not ("发送" or "接收")) continue;
            // 原声没识别出文字也留着（发出去过一段声音）
            if (r.Outcome != "raw" && string.IsNullOrWhiteSpace(r.Source) && string.IsNullOrWhiteSpace(r.Translation)) continue;
            rows.Add(new HistoryRow(day + tod, r));
        }
        return rows;
    }

    /// <summary>
    /// 找这一句的录音：同方向、同编号、在这一局开始之后、离这句完成时间最近的那段（同一天几局的编号会重复）。
    /// 没开“保存识别音频”或已被日志清理删掉时返回 null。
    /// </summary>
    public static string? FindRecording(string utterancesDir, DateTime sessionStart, string channel, long id, DateTime time)
        => new RecordingIndex(utterancesDir).Find(sessionStart, channel, id, time);

    /// <summary>录音目录的索引（目录里常有上万个文件，打开一局时只扫一遍）。</summary>
    public sealed class RecordingIndex
    {
        private readonly Dictionary<(string Dir, long Id), List<(DateTime At, string Path)>> _files = new();

        public RecordingIndex(string utterancesDir)
        {
            if (!Directory.Exists(utterancesDir)) return;
            foreach (var f in Directory.EnumerateFiles(utterancesDir, "*.wav"))
            {
                // yyyyMMdd-HHmmss-send-12
                var parts = Path.GetFileNameWithoutExtension(f).Split('-');
                if (parts.Length != 4 || parts[2] is not ("send" or "recv") || !long.TryParse(parts[3], out var id)) continue;
                if (ParseStamp(parts[0] + "-" + parts[1]) is not { } at) continue;
                var key = (parts[2], id);
                if (!_files.TryGetValue(key, out var list)) _files[key] = list = new();
                list.Add((at, f));
            }
        }

        public string? Find(DateTime sessionStart, string channel, long id, DateTime time)
        {
            if (!_files.TryGetValue((channel == "发送" ? "send" : "recv", id), out var list)) return null;
            string? best = null;
            DateTime bestAt = DateTime.MinValue;
            foreach (var (at, path) in list)
            {
                if (at < sessionStart.AddSeconds(-5) || at > time.AddSeconds(5)) continue;
                if (at > bestAt) { best = path; bestAt = at; }
            }
            return best;
        }
    }

    /// <summary>读录音（16 kHz 单声道 16 位），转成反馈保存用的采样。</summary>
    public static float[]? ReadRecording(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        using var r = new NAudio.Wave.WaveFileReader(path);
        if (r.WaveFormat.SampleRate != 16000 || r.WaveFormat.Channels != 1 || r.WaveFormat.BitsPerSample != 16) return null;
        var bytes = new byte[r.Length];
        int n = r.Read(bytes, 0, bytes.Length);
        return PcmConvert.Pcm16ToFloat(bytes.AsSpan(0, n));
    }

    public static DateTime? ParseStamp(string s)
        => DateTime.TryParseExact(s, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static double? Num(string s)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>延迟表的一行：逗号分隔，原文和译文带引号（里面的引号写成两个）。</summary>
    internal static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
