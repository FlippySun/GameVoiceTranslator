using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.Core.Feedback;

/// <summary>问题类型（对话卡片上的“反馈”）。</summary>
public static class FeedbackTypes
{
    public const string Misheard = "听错了";
    public const string Mistranslated = "翻错了";
    public const string ShouldNotSkip = "不该跳过";
    public const string ShouldNotPlay = "不该播报";
    public const string TooSlow = "太慢了";
    public const string Other = "其他";
    /// <summary>游戏里按“刚才那句不对”记下的：具体哪里不对，停止后在复盘里听一遍再填。</summary>
    public const string Marked = "游戏里标记";
    public static readonly string[] All = { Misheard, Mistranslated, ShouldNotSkip, ShouldNotPlay, TooSlow, Other };
}

/// <summary>对某一句话的反馈。同一局、同一方向、同一句只保留最新的一条。</summary>
public sealed class FeedbackRecord
{
    /// <summary>这一局的标识（点“开始”的时间，yyyyMMdd-HHmmss）。</summary>
    public string Session { get; set; } = "";
    public DateTime Time { get; set; }
    /// <summary>发送（我说的）/ 接收（队友说的）。</summary>
    public string Channel { get; set; } = "";
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public string Translation { get; set; } = "";
    /// <summary>这句的结果：done / backchannel / garbled… 以及界面上显示的状态（“语气词，不播报”）。</summary>
    public string Outcome { get; set; } = "";
    public string Status { get; set; } = "";
    public double? EndToPlayMs { get; set; }
    public List<string> Types { get; set; } = new();
    /// <summary>正确的原话（听错了时）。</summary>
    public string ExpectedSource { get; set; } = "";
    /// <summary>正确的译文（翻错了时）。</summary>
    public string ExpectedTranslation { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>同时做了术语改正：这个词 → 应该翻成（用来生成回归语料的关键词）。</summary>
    public string TermWord { get; set; } = "";
    public string TermTarget { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string Pack { get; set; } = "";
    public string Speaker { get; set; } = "";
    /// <summary>feedback\audio 下的录音文件名（没有录音为空）。</summary>
    public string AudioFile { get; set; } = "";

    public bool IsMe => Channel == "发送";
    public string Key => $"{Session}|{Channel}|{Id}";
}

/// <summary>
/// 反馈保存在配置目录的 feedback 文件夹（不在 logs 下，不会被日志清理删掉）：
/// feedback.jsonl 每行一条；audio\ 是对应句子的录音；corpus\ 是自动生成的回归语料。
/// </summary>
public sealed class FeedbackStore
{
    private readonly object _lock = new();

    public FeedbackStore(string configDir) => Directory = Path.Combine(configDir, "feedback");

    public string Directory { get; }
    public string FilePath => Path.Combine(Directory, "feedback.jsonl");
    public string AudioDirectory => Path.Combine(Directory, "audio");
    public string CorpusDirectory => Path.Combine(Directory, "corpus");

    private static readonly JsonSerializerOptions LineJson = new(AppConfig.JsonOptions) { WriteIndented = false };

    public List<FeedbackRecord> LoadAll()
    {
        lock (_lock)
        {
            if (!File.Exists(FilePath)) return new();
            var list = new List<FeedbackRecord>();
            foreach (var line in File.ReadLines(FilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try { if (JsonSerializer.Deserialize<FeedbackRecord>(line, LineJson) is { } r) list.Add(r); }
                catch (JsonException) { }
            }
            // 同一句多次反馈：保留最后一条
            return list.GroupBy(r => r.Key).Select(g => g.Last()).ToList();
        }
    }

    public FeedbackRecord? Find(string session, string channel, long id)
        => LoadAll().LastOrDefault(r => r.Session == session && r.Channel == channel && r.Id == id);

    /// <summary>保存（同一句覆盖之前的）。audio16k 不为空时另存录音。</summary>
    public void Save(FeedbackRecord r, float[]? audio16k = null)
    {
        lock (_lock)
        {
            System.IO.Directory.CreateDirectory(Directory);
            if (audio16k is { Length: > 0 })
            {
                System.IO.Directory.CreateDirectory(AudioDirectory);
                r.AudioFile = $"{r.Session}-{(r.IsMe ? "send" : "recv")}-{r.Id}.wav";
                using var w = new NAudio.Wave.WaveFileWriter(Path.Combine(AudioDirectory, r.AudioFile), new NAudio.Wave.WaveFormat(16000, 16, 1));
                w.Write(PcmConvert.FloatToPcm16(audio16k));
            }
            var all = LoadAll().Where(x => x.Key != r.Key).Append(r).OrderBy(x => x.Time).ToList();
            File.WriteAllLines(FilePath, all.Select(x => JsonSerializer.Serialize(x, LineJson)));
        }
    }

    public void Remove(FeedbackRecord r)
    {
        lock (_lock)
        {
            var all = LoadAll().Where(x => x.Key != r.Key).ToList();
            File.WriteAllLines(FilePath, all.Select(x => JsonSerializer.Serialize(x, LineJson)));
            if (!string.IsNullOrEmpty(r.AudioFile)) try { File.Delete(Path.Combine(AudioDirectory, r.AudioFile)); } catch { }
        }
    }

    // =====================================================================
    // 回归语料
    // =====================================================================

    public sealed record CorpusResult(int Translation, int Manual, int Asr);

    /// <summary>
    /// 把全部反馈重新生成为回归语料（幂等，按方向 + 原文去重）：
    /// corpus\zh2en.tsv / en2zh.tsv：原文<TAB>必须包含的词<TAB>参考译文。做过术语改正的，必须包含的词就是改正后的译法；
    /// 只填了正确译文的，第二列留空，GVT.Replay 会并排打印、标为需人工核对。
    /// corpus\asr-en\ / asr-zh\：标了“听错了”、填了正确原话、并且有录音的，写成 NNN.wav + NNN.txt（和 samples\en 一样），可以直接回放。
    /// </summary>
    public CorpusResult RebuildCorpus()
    {
        var all = LoadAll();
        System.IO.Directory.CreateDirectory(CorpusDirectory);
        int tr = 0, manual = 0;
        foreach (var me in new[] { true, false })
        {
            // 回归语料只收中英两个方向（回放工具按这两组跑）；别的语种的反馈不混进来
            var rows = all.Where(r => r.IsMe == me && !string.IsNullOrWhiteSpace(r.Source)
                    && GVT.Core.Language.LanguageText.Guess(r.Source) == (me ? "zh" : "en")
                    && (!string.IsNullOrWhiteSpace(r.TermTarget) || !string.IsNullOrWhiteSpace(r.ExpectedTranslation)))
                .GroupBy(r => Clean(r.Source)).Select(g => g.Last()).ToList();
            var sb = new StringBuilder()
                .AppendLine($"# {(me ? "中文 → 英文" : "英文 → 中文")}：由软件内“反馈”自动生成（{DateTime.Now:yyyy-MM-dd HH:mm}），请勿手工修改，会被覆盖。")
                .AppendLine("# 格式：原文<TAB>译文必须包含的词（| 分隔，/ 任选其一）<TAB>参考译文（只供人工核对）");
            foreach (var r in rows)
            {
                var must = Clean(r.TermTarget);
                sb.AppendLine($"{Clean(r.Source)}\t{must}\t{Clean(r.ExpectedTranslation)}");
                if (must.Length > 0) tr++; else manual++;
            }
            File.WriteAllText(Path.Combine(CorpusDirectory, me ? "zh2en.tsv" : "en2zh.tsv"), sb.ToString(), new UTF8Encoding(false));
        }

        int asr = 0;
        foreach (var me in new[] { true, false })
        {
            var dir = Path.Combine(CorpusDirectory, me ? "asr-zh" : "asr-en");
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            var rows = all.Where(r => r.IsMe == me && r.Types.Contains(FeedbackTypes.Misheard)
                && !string.IsNullOrWhiteSpace(r.ExpectedSource) && !string.IsNullOrEmpty(r.AudioFile)
                && File.Exists(Path.Combine(AudioDirectory, r.AudioFile))).ToList();
            if (rows.Count == 0) continue;
            System.IO.Directory.CreateDirectory(dir);
            int i = 0;
            foreach (var r in rows)
            {
                i++;
                File.Copy(Path.Combine(AudioDirectory, r.AudioFile), Path.Combine(dir, $"{i:D3}.wav"), true);
                File.WriteAllText(Path.Combine(dir, $"{i:D3}.txt"), r.ExpectedSource.Trim());
                asr++;
            }
        }
        return new CorpusResult(tr, manual, asr);

        static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    // =====================================================================
    // 导出反馈包
    // =====================================================================

    /// <summary>
    /// 打包反馈：feedback.jsonl、回归语料、我的术语、去掉设备名的配置、有反馈的那几天的运行日志和延迟表，可选录音。
    /// 永远不包含 API Key。返回打包进去的文件数。
    /// </summary>
    public int ExportPackage(string zipPath, bool includeAudio, string configDir, string version)
    {
        RebuildCorpus();
        var all = LoadAll();
        if (File.Exists(zipPath)) File.Delete(zipPath);
        int n = 0;
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        void AddFile(string path, string entry)
        {
            if (!File.Exists(path)) return;
            if (Path.GetFileName(path).Contains(".key", StringComparison.OrdinalIgnoreCase)) return;
            zip.CreateEntryFromFile(path, entry);
            n++;
        }
        void AddText(string entry, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            w.Write(text);
            n++;
        }

        AddFile(FilePath, "feedback.jsonl");
        if (System.IO.Directory.Exists(CorpusDirectory))
            foreach (var f in System.IO.Directory.EnumerateFiles(CorpusDirectory, "*", SearchOption.AllDirectories))
                AddFile(f, "corpus/" + Path.GetRelativePath(CorpusDirectory, f).Replace('\\', '/'));
        if (includeAudio && System.IO.Directory.Exists(AudioDirectory))
            foreach (var f in System.IO.Directory.EnumerateFiles(AudioDirectory, "*.wav"))
                AddFile(f, "audio/" + Path.GetFileName(f));
        // 我的术语里的队友和自己的名字不外传
        var myTerms = SafeFile.ReadJson<MyTerms>(Path.Combine(configDir, "my-terms.json"), AppConfig.JsonOptions);
        if (myTerms?.Entries != null)
        {
            myTerms.Entries.RemoveAll(PlayerNames.IsPerson);
            AddText("my-terms.json", JsonSerializer.Serialize(myTerms, AppConfig.JsonOptions));
        }

        var cfgPath = Path.Combine(configDir, "config.json");
        if (File.Exists(cfgPath))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(cfgPath), AppConfig.JsonOptions) ?? new AppConfig();
                // 设备名可能带个人信息（电脑名、耳机型号），去掉
                cfg.Send.MicDevice = cfg.Send.MicDevice.Length > 0 ? "<已去除>" : "";
                cfg.Receive.HeadphoneDevice = cfg.Receive.HeadphoneDevice.Length > 0 ? "<已去除>" : "";
                AddText("config.json", JsonSerializer.Serialize(cfg, AppConfig.JsonOptions));
            }
            catch (Exception ex) { Log.Warn("导出配置失败：" + ex.Message); }
        }

        // 有反馈的那几天的日志
        var days = all.Select(r => r.Time.ToString("yyyyMMdd")).ToHashSet();
        var logs = Path.Combine(configDir, "logs");
        if (System.IO.Directory.Exists(logs))
            foreach (var f in System.IO.Directory.EnumerateFiles(logs, "*.*"))
            {
                var name = Path.GetFileName(f);
                if (!(name.StartsWith("app-") || name.StartsWith("latency-"))) continue;
                if (!days.Any(d => name.Contains("-" + d + "-"))) continue;
                AddFile(f, "logs/" + name);
            }

        AddText("about.txt",
            $"游戏双译 {version}\n系统：{Environment.OSVersion}\n导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n反馈 {all.Count} 条\n" +
            "日志里有你和队友说过的话，分享前请确认。API Key 不在里面。\n");
        return n;
    }
}
