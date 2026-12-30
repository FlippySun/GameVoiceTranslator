using System.Diagnostics;
using System.Globalization;
using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Pipeline;
using NAudio.Wave;

// 离线回放测试工具：不需要声卡和游戏，直接用文本/录音文件跑真实的云端链路，测质量和延迟。
//
//   GVT.Replay devices                                   列出音频设备
//   GVT.Replay mt    <corpus.tsv> [--dir zh2en|en2zh] [--translator mt|llm]
//                    只测翻译。每行：原文<TAB>必须出现的关键词（用 | 分隔，可省略）
//   GVT.Replay regress [--runs 2] [--par 4] [--pack cs2] [--update-baseline] [--env local|ci]
//                    翻译回归测试：跑 corpus/ 的全部固定语料（只用内置术语包），和 corpus/baseline.json 比较，变差返回 1
//   GVT.Replay synth <corpus.tsv> --out <dir> [--voice longanyang]
//                    用合成语音把语料读成 16 kHz WAV，作为识别测试音频
//   GVT.Replay run   <wav目录> [--dir zh2en|en2zh|ja2zh|zh2ko…] [--fast]
//                    完整链路：按真实速度推流 → 识别 → 翻译 → 合成，记录每一步耗时，输出译音 WAV

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0) { PrintUsage(); return 1; }

string Opt(string name, string def)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
}
bool Flag(string name) => args.Contains(name);

var cfg = AppConfig.LoadOrCreate();
VoiceCatalog.LoadCustom(cfg);
var sendVoiceOpt = Array.IndexOf(args, "--send-voice") is var svi and >= 0 && svi + 1 < args.Length ? args[svi + 1] : null;
if (sendVoiceOpt != null) cfg.Send.Voice = sendVoiceOpt;
var modelOpt = Opt("--model", "");
if (modelOpt != "") cfg.DashScope.LlmModel = modelOpt;
var translatorOpt = Opt("--translator", "");
if (translatorOpt == "llm") cfg.DashScope.Translator = TranslatorKind.Llm;
if (translatorOpt == "mt") cfg.DashScope.Translator = TranslatorKind.Mt;
// --dir 原话语种2目标语种（zh/en/ja/ko）。原话是我说的语言时按发送链路跑，否则按接收链路
var direction = Opt("--dir", "zh2en").Split('2') is [var dirFrom, var dirTo] && GVT.Core.Language.Lang.IsSupported(dirFrom) && GVT.Core.Language.Lang.IsSupported(dirTo)
    ? new Direction(dirFrom, dirTo)
    : Direction.ZhToEn;

try
{
    switch (args[0])
    {
        case "lang-support":
            return await LangSupport.RunAsync(cfg, SecretStore.GetApiKey()!, Opt("--out", "samples/lang-probe"), Flag("--preview"), Opt("--lang", ""));
        case "gen-lang" when args.Length >= 3:
            return await GenLang.RunAsync(cfg, SecretStore.GetApiKey()!, args[1], args[2]);
        case "devices":
            Console.WriteLine("播放设备：");
            foreach (var d in DeviceCatalog.ListRender()) Console.WriteLine("  " + d);
            Console.WriteLine("录音设备：");
            foreach (var d in DeviceCatalog.ListCapture()) Console.WriteLine("  " + d);
            Console.WriteLine(DefaultDevices.Describe());
            return 0;
        case "service-check":
        {
            // 开始前检查：--key 换成别的 Key（试填错的情况），--voice 换成不存在的音色
            var ck = Opt("--key", SecretStore.GetApiKey() ?? "");
            if (Opt("--voice", "") is { Length: > 0 } cv) cfg.Send.Voice = cv;
            if (Opt("--url", "") is { Length: > 0 } cu) { cfg.DashScope.CompatibleBaseUrlOverride = "https://" + cu + "/compatible-mode/v1"; cfg.DashScope.WebSocketUrlOverride = "wss://" + cu + "/api-ws/v1/inference"; }
            var meter = new UsageMeter(cfg.Budget);
            var csvc = new DashScopeServices(cfg.DashScope, ck, TermStore.LoadActive(cfg));
            csvc.Charged += meter.Add;
            csvc.Charged += c => Console.WriteLine($"  {c}");
            var csw = Stopwatch.StartNew();
            var problems = await GVT.Core.Setup.ServiceCheck.RunAsync(csvc, cfg, CancellationToken.None);
            Console.WriteLine($"{csw.ElapsedMilliseconds} ms，{problems.Count} 个问题，{meter}");
            foreach (var p in problems) Console.WriteLine($"[{p.Kind}{(p.Blocking ? " 不能开始" : "")}] {p.Title}\n    {p.Detail}");
            return problems.Count == 0 ? 0 : 1;
        }
        case "save-key":
        {
            // 从标准输入读取 Key 并用 DPAPI 加密保存，不回显
            var k = Console.In.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(k)) { Console.Error.WriteLine("没有读到 Key"); return 1; }
            SecretStore.SaveApiKey(k);
            Console.WriteLine($"已加密保存（{k[..6]}…，长度 {k.Length}）");
            return 0;
        }
        case "asr-dump" when args.Length > 1:
        {
            // 打印识别服务返回的原始 JSON（看字级时间戳）
            var key = SecretStore.GetApiKey()!;
            var samples = Load16kMono(args[1]);
            await using var s = FunAsrSession.Start(cfg.DashScope, key, new AsrRequest(Opt("--lang", "en")) { Model = Opt("--asr", "") });
            s.RawMessage += m => { if (m.Contains("\"sentence_end\":true") || m.Contains("\"usage\":{")) Console.WriteLine(m); };
            for (int off = 0; off < samples.Length; off += 1600) { s.Push(samples.AsSpan(off, Math.Min(1600, samples.Length - off))); await Task.Delay(100); }
            Console.WriteLine("最终：" + await s.FinishAsync(CancellationToken.None));
            return 0;
        }
        case "engine-smoke":
        {
            // 用真实设备启动整套引擎几秒钟（不说话就不会产生任何声音或费用），确认设备都能打开
            var (g, svc) = Services();
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
            using var engine = new Engine(cfg, svc, g, root ?? AppContext.BaseDirectory);
            Log.Line += l => Console.WriteLine("  " + l);
            engine.Start();
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(1000);
                var st = engine.GetStatus();
                Console.WriteLine($"  发送 {st.SendStage} 麦克风 {st.MicDb:F0} dB | 接收 {st.ReceiveStage} 来源 {st.SourceDb:F0} dB | {st.Warning}");
            }
            engine.Stop();
            return 0;
        }
        case "tts-test" when args.Length > 1:
        {
            // 用指定音色和风格合成一句，测首包延迟并保存 WAV
            var key = SecretStore.GetApiKey()!;
            var vid = args[1];
            var style = Enum.Parse<VoiceStyle>(Opt("--style", "Casual"), true);
            var lang = VoiceCatalog.Find(vid)?.Language ?? "en";
            var text = Opt("--text", lang == "en" ? "Yo, two on the left, second floor. Don't push yet, wait for me." : "左边二楼有两个人，先别冲，等我一下。");
            var v = VoiceCatalog.Resolve(vid, 1.0, style, "", cfg.DashScope.TtsModel, lang);
            var sw = Stopwatch.StartNew();
            long first = -1; var all = new List<float>();
            await using (var tts = CosyVoiceSession.Prepare(cfg.DashScope, key, v))
            {
                await Task.Delay(300); // 模拟预热（真实链路里与翻译并行）
                sw.Restart();
                var chars = await tts.SpeakAsync(text, s => { if (first < 0) first = sw.ElapsedMilliseconds; all.AddRange(s); }, CancellationToken.None);
                Directory.CreateDirectory("samples/voices");
                var path = Path.Combine("samples/voices", $"{vid}-{style}.wav");
                using var w = new WaveFileWriter(path, new WaveFormat(cfg.DashScope.TtsSampleRate, 16, 1));
                w.Write(PcmConvert.FloatToPcm16(all.ToArray()));
                Console.WriteLine($"{vid} {style} ({v.Model})：首包 {first} ms，时长 {all.Count / (double)cfg.DashScope.TtsSampleRate:F1}s，计费 {chars} 字符 → {path}");
            }
            return 0;
        }
        case "asr-probe" when args.Length > 1:
        {
            // 按真实语速推一段录音，打印中间结果到达的时间（看识别模型是否边说边出字）
            var model = Opt("--model", "qwen3-asr-flash-realtime");
            var wav = args[1];
            using var r = new NAudio.Wave.WaveFileReader(wav);
            var bytes = new byte[r.Length]; int n = r.Read(bytes, 0, bytes.Length);
            var samples = new float[n / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var silence = Opt("--silence", "") is { Length: > 0 } sil ? int.Parse(sil) : (int?)null;
            await using var s = DashScopeServices.StartAsr(cfg.DashScope, SecretStore.GetApiKey()!, new AsrRequest(Opt("--lang", "") is { Length: > 0 } l ? l : null) { Model = model, MaxSentenceSilenceMs = silence });
            if (s is ISentenceAsr sa) sa.SentenceFinal += (id, t) => Console.WriteLine($"  {sw.ElapsedMilliseconds,5} ms  分句终稿 #{id}：{t}");
            s.Partial += t => Console.WriteLine($"  {sw.ElapsedMilliseconds,5} ms  中间结果：{t}");
            for (int off = 0; off < samples.Length; off += 1600) { s.Push(samples.AsSpan(off, Math.Min(1600, samples.Length - off))); await Task.Delay(100); }
            Console.WriteLine($"  {sw.ElapsedMilliseconds,5} ms  音频推完（{samples.Length / 16000.0:F2} 秒）");
            var text = await s.FinishAsync(CancellationToken.None);
            Console.WriteLine($"  {sw.ElapsedMilliseconds,5} ms  最终：{text}");
            return 0;
        }
        case "spk-eval" when args.Length > 1:
            return SpkEval.Run(args[1], Opt("--lab", "") is { Length: > 0 } lab ? lab : null, Opt("--utt", "") is { Length: > 0 } utt ? utt : null,
                Opt("--session", "") is { Length: > 0 } ses ? ses : null, float.Parse(Opt("--threshold", "0.5"), System.Globalization.CultureInfo.InvariantCulture));
        case "names":
            return await NamesProbe.RunAsync(cfg, SecretStore.GetApiKey()!, Opt("--utt", Path.Combine(GVT.Core.Pipeline.Log.LogDirectory, "utterances")),
                Opt("--names", "").Split(',', StringSplitOptions.RemoveEmptyEntries), int.Parse(Opt("--others", "300")), Opt("--out", "names-probe.tsv"));
        case "asked":
            return AskedProbe.Run(Opt("--utt", Path.Combine(GVT.Core.Pipeline.Log.LogDirectory, "utterances")),
                Opt("--names", "").Split(',', StringSplitOptions.RemoveEmptyEntries), int.Parse(Opt("--sample", "100")));
        case "urgency":
            return UrgencyProbe.Run(args);
        case "denoise" when Opt("--score", "") is { Length: > 0 } scored:
            DenoiseProbe.Score(scored);
            return 0;
        case "denoise":
            return await DenoiseProbe.RunAsync(cfg, SecretStore.GetApiKey()!, Opt("--model", "gtcrn_simple.onnx"),
                int.Parse(Opt("--count", "200")), Opt("--out", "denoise.tsv"));
        case "live":
            return await LiveProbe.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, Opt("--dir", "live-clips"),
                Opt("--model", "qwen3.8-livetranslate-flash-realtime"), Opt("--out", "live.tsv"), !Flag("--no-terms"));
        case "release":
            return await ReleaseProbe.RunAsync(args, cfg, () => TermStore.LoadActive(cfg).HotwordsFor(Direction.ZhToEn), () => SecretStore.GetApiKey()!);
        case "tone":
            return await ToneProbe.RunAsync(cfg, Opt("--out", "samples/tone"));
        case "emotion":
            return await EmotionProbe.RunAsync(cfg, Opt("--out", "samples/emotion"));
        case "segments" when args.Length > 1:
            return await SegmentProbe.RunAsync(cfg, TermStore.LoadActive(cfg), Services().Item2, args[1],
                Opt("--silence", "200,300,400,700").Split(',').Select(int.Parse).ToArray(), double.Parse(Opt("--min-seconds", "4")),
                Opt("--since", "20261226"), Opt("--out", "samples/segments"), Flag("--reuse"), Opt("--translate", ""), int.Parse(Opt("--par", "6")),
                Opt("--local-pause", "200,300,400").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray());
        case "emotion-labels":
            return await EmotionProbe.LabelsAsync(Services().Item2.Translator, Path.Combine(Log.LogDirectory, "utterances"));
        case "review":
            return await ReviewProbe.RunAsync(cfg, Services().Item2, Opt("--session", "") is { Length: > 0 } csv ? csv : null, int.Parse(Opt("--sample", "0")),
                Opt("--model", GVT.Core.Feedback.SessionReview.Model), Opt("--out", "") is { Length: > 0 } outPath ? outPath : null);
        case "asr-ab" when args.Length > 1:
            return await AsrAb.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1],
                Opt("--variants", "").Split(',', StringSplitOptions.RemoveEmptyEntries), int.Parse(Opt("--limit", "100000")),
                int.Parse(Opt("--realtime", "0")), Opt("--out", "asr-ab.tsv"), int.Parse(Opt("--par", "8")),
                Opt("--hot", "").Split(',', StringSplitOptions.RemoveEmptyEntries), int.Parse(Opt("--hot-weight", "4")));
        case "partial-probe" when args.Length > 1:
            return await PartialProbe.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1],
                Opt("--variants", "").Split(',', StringSplitOptions.RemoveEmptyEntries), int.Parse(Opt("--limit", "60")),
                int.Parse(Opt("--par", "8")), Opt("--out", "partial-probe.tsv"));
        case "partial-rescore" when args.Length > 2:
            return PartialProbe.Rescore(args[1], args[2]);
        case "spec-probe" when args.Length > 1:
            return await SpecProbe.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1],
                Opt("--prefix", ""), int.Parse(Opt("--limit", "100000")), int.Parse(Opt("--pause", "200")), int.Parse(Opt("--par", "8")));
        case "lang-probe" when args.Length > 1:
            return await LangProbe.RunAsync(cfg, SecretStore.GetApiKey()!, args[1], Opt("--prefix", ""), Opt("--out", "lang-probe.tsv"), int.Parse(Opt("--par", "8")));
        case "natural-ab" when args.Length > 1:
            return await NaturalAb.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1],
                Opt("--variants", "qwen-flash@old,qwen-flash@new").Split(',', StringSplitOptions.RemoveEmptyEntries),
                Opt("--judges", "deepseek-v4-pro,glm-5.4").Split(',', StringSplitOptions.RemoveEmptyEntries),
                int.Parse(Opt("--n", "40")), int.Parse(Opt("--par", "6")), Opt("--out", "natural-ab.tsv"), Opt("--cache", "natural-ab-cache.json"));
        case "models":
        {
            // 列出这个 Key 能用的模型（只打印包含关键字的）
            using var http = new HttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, cfg.DashScope.CompatibleBaseUrl.TrimEnd('/') + "/models");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", SecretStore.GetApiKey());
            var json = await (await http.SendAsync(req)).Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var filter = args.Length > 1 ? args[1] : "";
            foreach (var m in doc.RootElement.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Where(id => id.Contains(filter)).OrderBy(x => x))
                Console.WriteLine(m);
            return 0;
        }
        case "hear-cases":
            if (Flag("--send")) return HearEval.SendCases(Opt("--logs", GVT.Core.Pipeline.Log.LogDirectory), Opt("--since", "00000000"), Opt("--out", "samples/hear-send/cases.tsv"));
            return Flag("--forced")
                ? HearEval.ForcedCases(Opt("--logs", GVT.Core.Pipeline.Log.LogDirectory), Opt("--since", "00000000"), Opt("--out", "samples/hear-forced/cases.tsv"))
                : HearEval.Cases(Opt("--logs", GVT.Core.Pipeline.Log.LogDirectory), Opt("--since", "00000000"), int.Parse(Opt("--n", "300")), Opt("--out", "samples/hear-eval/cases.tsv"));
        case "hear-run" when args.Length > 1:
            return await HearEval.RunAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1], Opt("--only", ""));
        case "hear-translate" when args.Length > 2:
            return await HearEval.TranslateAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1], args[2]);
        case "say" when args.Length > 3:
        {
            // say <from> <to> <文字> [前几句…]：按正式流程翻一句
            var tr = new QwenTranslator(cfg.DashScope, SecretStore.GetApiKey()!, TermStore.LoadActive(cfg));
            var r = await tr.TranslateAsync(args[3], new Direction(args[1], args[2]), args[4..], CancellationToken.None);
            Console.WriteLine($"{args[3]} → {r.Text}");
            return 0;
        }
        case "hear-mine" when args.Length > 1:
            return await HearEval.MineAsync(cfg, TermStore.LoadActive(cfg), SecretStore.GetApiKey()!, args[1]);
        case "hear-diff" when args.Length > 1:
            return HearEval.Diff(args[1]);
        case "hear-score" when args.Length > 1:
            return await HearEval.ScoreAsync(cfg, SecretStore.GetApiKey()!, args[1]);
        case "lang-judge" when args.Length > 1:
            return await LangJudge.RunAsync(cfg, SecretStore.GetApiKey()!, args[1]);
        case "lang-cases":
            return LangCompare.Cases(cfg, Opt("--logs", GVT.Core.Pipeline.Log.LogDirectory), Opt("--out", "samples/lang-compare/rows.tsv"));
        case "lang-eval" when args.Length > 1:
            return await LangCompare.EvalAsync(cfg, SecretStore.GetApiKey()!, args[1], Opt("--out", "samples/lang-compare/eval.tsv"),
                Opt("--kind", "text"), Opt("--model", cfg.DashScope.LlmModel), Opt("--prompt", ""),
                Opt("--keys", "") is { Length: > 0 } keys ? keys : null, int.Parse(Opt("--par", "6")));
        case "lang-score" when args.Length > 2:
            // lang-score rows.tsv labels.tsv 名字=结果.tsv …
            return LangCompare.Score(args[1], args[2], args.Skip(3).Where(a => a.Contains('=')).Select(a => (a.Split('=')[0], a.Split('=')[1])).ToList(), args.Contains("--verbose"));
        case "env-check":
        {
            var issues = GVT.Core.Setup.EnvironmentCheck.Run(cfg, SecretStore.HasApiKey);
            Console.WriteLine(issues.Count == 0 ? "开始前检查：全部通过" : string.Join(Environment.NewLine, issues.Select(i => $"[{i.Fix}] {i.Title}：{i.Detail}")));
            return 0;
        }
        case "driver-download":
        {
            // 从 VB-Audio 官网下载虚拟声卡安装包并校验签名（不安装）
            var dir = await GVT.Core.Setup.DriverPackages.PrepareAsync(GVT.Core.Setup.DriverPackages.All, new Progress<string>(Console.WriteLine));
            foreach (var p in GVT.Core.Setup.DriverPackages.All)
            {
                var path = GVT.Core.Setup.DriverPackages.SetupPath(dir, p);
                Console.WriteLine($"{p.Part}: {path} 签名可信 = {GVT.Core.Setup.DriverPackages.IsTrusted(path)}");
            }
            return 0;
        }
        case "vocab-list":
            foreach (var p in new[] { "gvtzh", "gvten" })
                Console.WriteLine(p + ": " + string.Join(", ", await AsrVocabulary.ListAsync(cfg.DashScope, SecretStore.GetApiKey()!, p)));
            return 0;
        case "voice-lab":
            return await VoiceLab(Opt("--out", "voice-lab"));
        case "backchannel-stats" when args.Length > 1:
        {
            // 用新的语气词规则重新统计历史日志里接收方向的句子
            var srcs = args.Skip(1).SelectMany(File.ReadAllLines).Where(l => l.Contains(",接收,") && l.Contains(",done,"))
                .Select(l => { var q = l.Split('"'); return q.Length > 1 ? q[1] : ""; }).Where(s => s != "").ToList();
            var skipped = srcs.Where(s => GVT.Core.Pipeline.TranslationChannel.IsBackchannel(s)).ToList();
            Console.WriteLine($"接收方向共 {srcs.Count} 句，新规则下不再播报 {skipped.Count} 句（{100.0 * skipped.Count / Math.Max(1, srcs.Count):F0}%）");
            foreach (var g in skipped.GroupBy(s => s.ToLowerInvariant().Trim('.', '。', '!', '?', ',')).OrderByDescending(g => g.Count()).Take(25))
                Console.Write($"{g.Key}×{g.Count()}  ");
            Console.WriteLine();
            var kept1 = srcs.Where(s => System.Text.RegularExpressions.Regex.Matches(s, @"[A-Za-z']+").Count == 1 && !GVT.Core.Pipeline.TranslationChannel.IsBackchannel(s)).ToList();
            Console.WriteLine($"仍会播报的单词句：{string.Join("  ", kept1.GroupBy(s => s.ToLowerInvariant()).OrderByDescending(g => g.Count()).Take(20).Select(g => g.Key + "×" + g.Count()))}");
            return 0;
        }
        case "probe":
            return await Probe();
        case "sessions" when args.Length > 1:
        {
            var dev = DeviceCatalog.FindRender(args[1]);
            var sessions = dev.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                string proc;
                try { proc = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID).ProcessName; } catch { proc = "?"; }
                Console.WriteLine($"  {proc} (pid {s.GetProcessID}) 状态 {s.State} 峰值 {s.AudioMeterInformation.MasterPeakValue:F3}");
            }
            return 0;
        }
        case "listen" when args.Length > 1:
        {
            // 只录不放：每 250 ms 打印一次峰值，用来确认虚拟线空闲时是否真的安静
            using var cap = new CaptureSource(DeviceCatalog.FindCapture(args[1]));
            float peak = -120f;
            cap.Data += s => { var p = PcmConvert.PeakDb(s); if (p > peak) peak = p; };
            cap.Start();
            for (int i = 0; i < 12; i++) { await Task.Delay(250); Console.Write($"{peak:F0} "); peak = -120f; }
            Console.WriteLine();
            return 0;
        }
        case "cable-test" when args.Length > 2:
            return await CableTest(args[1], args[2]);
        case "set-default" when args.Length > 2:
            var flow = args[1] == "capture" ? NAudio.CoreAudioApi.DataFlow.Capture : NAudio.CoreAudioApi.DataFlow.Render;
            bool? comms = Flag("--comms") ? true : Flag("--media") ? false : null;
            Console.WriteLine("已设为默认：" + DefaultDevices.Set(flow, args[2], comms));
            return 0;
        case "mt" when args.Length > 1:
            return await RunMt(args[1]);
        case "pack-index":
        {
            // 维护社区术语包：按 community/packs/*.json 重新生成 index.json
            var repo = AppContext.BaseDirectory;
            while (repo != null && !File.Exists(Path.Combine(repo, "GameVoiceTranslator.sln"))) repo = Path.GetDirectoryName(repo);
            var dir = Opt("--dir", Path.Combine(repo ?? ".", "community", "packs"));
            var indexPath = Path.Combine(dir, "index.json");
            var old = File.Exists(indexPath) ? PackCatalog.ParseIndex(File.ReadAllBytes(indexPath)) : null;
            var index = PackCatalog.BuildIndex(dir, old);
            File.WriteAllText(indexPath, System.Text.Json.JsonSerializer.Serialize(index, AppConfig.JsonOptions) + "\n", new UTF8Encoding(false));
            foreach (var p in index.Packs) Console.WriteLine($"{p.Id,-16} {p.Version,-12} {p.Entries,4} 词 {p.Callouts,3} 报点  {p.Name}");
            Console.WriteLine($"已写入 {indexPath}（{index.Packs.Count} 个包）");
            return 0;
        }
        case "clone" when args.Length > 1:
            // 声音复刻实测：GVT.Replay clone 我的录音.wav [--models qwen-audio-3.1-tts-flash,cosyvoice-v3.5-flash] [--lang zh] [--keep]
            return await CloneSpike.RunAsync(cfg, SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key"), args[1],
                Opt("--models", "qwen-audio-3.1-tts-flash,cosyvoice-v3.5-flash").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Opt("--lang", "zh"), Opt("--out", Path.Combine(Log.LogDirectory, $"clone-{DateTime.Now:yyyyMMdd-HHmmss}")), Flag("--keep"),
                Opt("--voice", cfg.Send.Voice));
        case "clone-sim" when args.Length > 1:
            // 声音复刻“像不像本人”：GVT.Replay clone-sim <utterances 目录> --ref 20261128,20261206 --sample 20261219 --holdout 20261221
            return await CloneSim.RunAsync(cfg, SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key"), args[1],
                Opt("--ref", "").Split(',', StringSplitOptions.RemoveEmptyEntries), Opt("--sample", ""), Opt("--holdout", ""),
                Opt("--variants", "").Split(',', StringSplitOptions.RemoveEmptyEntries), double.Parse(Opt("--sample-seconds", "20"), CultureInfo.InvariantCulture),
                Opt("--out", Path.Combine(Log.LogDirectory, $"clone-sim-{DateTime.Now:yyyyMMdd-HHmmss}")), Flag("--keep"),
                Opt("--synths", "").Split(',', StringSplitOptions.RemoveEmptyEntries),
                Opt("--base-en", "Andy_v3.1,Kai").Split(',', StringSplitOptions.RemoveEmptyEntries),
                Opt("--base-zh", "longhan_v3.1").Split(',', StringSplitOptions.RemoveEmptyEntries),
                Opt("--existing", "").Split(',', StringSplitOptions.RemoveEmptyEntries));
        case "clone-tune" when args.Length > 1:
            // 短句口音、长句音色、情绪样本：逐项对比（见 CloneTune.cs）
            return await CloneTune.RunAsync(cfg, SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key"), args[1],
                Opt("--ref", "").Split(',', StringSplitOptions.RemoveEmptyEntries), Opt("--voices", ""), Opt("--samples", ""),
                Opt("--synths", "plain").Split(',', StringSplitOptions.RemoveEmptyEntries), Opt("--sets", "short,long").Split(',', StringSplitOptions.RemoveEmptyEntries),
                !Flag("--no-judge"), Opt("--out", Path.Combine(Log.LogDirectory, $"clone-tune-{DateTime.Now:yyyyMMdd-HHmmss}")));
        case "clone-score" when args.Length > 2:
            return CloneSim.Score(args[1], Opt("--ref", "").Split(',', StringSplitOptions.RemoveEmptyEntries), args[2]);
        case "soundboard-manifest":
        {
            // 维护自带语音包：按 assets/soundboard/official.json 列的文件补上时长、SHA 和统一响度用的音量
            var repo = AppContext.BaseDirectory;
            while (repo != null && !File.Exists(Path.Combine(repo, "GameVoiceTranslator.sln"))) repo = Path.GetDirectoryName(repo);
            var dir = Opt("--dir", Path.Combine(repo ?? ".", "assets", "soundboard"));
            var path = Path.Combine(dir, GVT.Core.Soundboard.SoundboardStore.ManifestName);
            var m = System.Text.Json.JsonSerializer.Deserialize<GVT.Core.Soundboard.SoundboardManifest>(File.ReadAllText(path), AppConfig.JsonOptions)!;
            GVT.Core.Soundboard.SoundboardStore.FillManifest(m, dir);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(m, AppConfig.JsonOptions) + "\n", new UTF8Encoding(false));
            foreach (var c in m.Clips) Console.WriteLine($"{c.File}  {c.Seconds,6:F2} 秒  音量 ×{c.Gain:F2}  {c.Name}");
            Console.WriteLine($"已更新 {path}（{m.Clips.Count} 段，{m.Clips.Sum(c => c.Seconds):F0} 秒）");
            return 0;
        }
        case "suggestions" when args.Length > 1:
        {
            // 汇总玩家提交的术语建议（软件里“帮助改进内置术语包”生成的 .json）
            var files = Directory.GetFiles(args[1], "*.json", SearchOption.AllDirectories)
                .Select(f => { try { return TermSuggestions.FromJson(File.ReadAllText(f)); } catch { Console.WriteLine("跳过（格式不对）：" + f); return null; } })
                .Where(f => f != null).Cast<TermSuggestionFile>().ToList();
            Console.WriteLine($"{files.Count} 份建议：");
            Console.WriteLine("| 份数 | 术语包 | 类型 | 英文 | 建议的中文 | 对话记录里改正过 |");
            Console.WriteLine("|---|---|---|---|---|---|");
            foreach (var s in TermSuggestions.Aggregate(files))
                Console.WriteLine($"| {s.Count} | {s.Pack} | {s.Kind} | {s.En} | {s.Zh} | {(s.FromConversation ? "是" : "")} |");
            return 0;
        }
        case "regress":
        {
            var repo = AppContext.BaseDirectory;
            while (repo != null && !File.Exists(Path.Combine(repo, "GameVoiceTranslator.sln"))) repo = Path.GetDirectoryName(repo);
            var corpusDir = Opt("--corpus", Path.Combine(repo ?? ".", "corpus"));
            var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key：先在主程序里保存，或设置环境变量 DASHSCOPE_API_KEY。");
            return await Regress.RunAsync(cfg, key, new Regress.Options(
                corpusDir,
                Opt("--baseline", Path.Combine(corpusDir, "baseline.json")),
                Opt("--out", Path.Combine(corpusDir, "results")),
                int.Parse(Opt("--runs", "2")),
                int.Parse(Opt("--par", "4")),
                Opt("--env", Environment.GetEnvironmentVariable("CI") == "true" ? "ci" : "local"),
                Flag("--update-baseline"),
                Opt("--pack", "") is { Length: > 0 } p ? p : null,
                int.Parse(Opt("--limit", "0"))));
        }
        case "synth" when args.Length > 1:
            return await RunSynth(args[1], Opt("--out", "samples"), Opt("--voice", "longanyang"));
        case "run" when args.Length > 1:
            return await RunPipeline(args[1], Flag("--fast"));
        default:
            PrintUsage();
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("失败：" + ex.Message);
    return 1;
}

(Glossary, DashScopeServices) Services()
{
    var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key：先在主程序里保存，或设置环境变量 DASHSCOPE_API_KEY。");
    var glossary = TermStore.LoadActive(cfg);
    return (glossary, new DashScopeServices(cfg.DashScope, key, glossary));
}

static List<(string Text, string[] MustHave)> LoadCorpus(string path)
    => LoadCorpusWithReference(path).Select(c => (c.Text, c.MustHave)).ToList();

/// <summary>第三列（可选）是参考译文：软件内反馈里用户填的正确译文，没有关键词时只并排打印、人工核对。</summary>
static List<(string Text, string[] MustHave, string? Reference)> LoadCorpusWithReference(string path)
    => File.ReadAllLines(path)
        .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
        .Select(l =>
        {
            var parts = l.Split('\t');
            var must = parts.Length > 1 ? parts[1].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            var reference = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
            return (parts[0].Trim(), must, reference);
        }).ToList();

async Task<int> RunMt(string corpusPath)
{
    var (_, svc) = Services();
    var corpus = LoadCorpusWithReference(corpusPath);
    var outPath = Path.Combine(Log.LogDirectory, $"mt-{cfg.DashScope.Translator}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
    var sb = new StringBuilder("source,translation,ms,missing\n");
    var latencies = new List<double>();
    int fails = 0, manual = 0;
    foreach (var (text, must, reference) in corpus)
    {
        var sw = Stopwatch.StartNew();
        string tr;
        try
        {
            var res = await svc.Translator.TranslateAsync(text, direction, Array.Empty<string>(), CancellationToken.None);
            tr = res.Confidence == TranslationConfidence.High ? res.Text : $"[{res.Confidence}] {res.Text}";
        }
        catch (Exception ex) { tr = "<错误> " + ex.Message; }
        sw.Stop();
        latencies.Add(sw.Elapsed.TotalMilliseconds);
        // 关键词组内用 / 表示“任选其一”，以 ! 开头表示“译文里不能出现”（规则和 regress 一样）
        var missing = GVT.Core.Quality.Regression.Missing(tr, must);
        if (must.Length == 0 && reference != null)
        {
            // 只有参考译文、没有关键词：不判对错，并排打印给人看
            manual++;
            Console.WriteLine($"? {sw.ElapsedMilliseconds,5}ms  {text}  →  {tr}   参考：{reference}（需人工核对）");
            sb.AppendLine($"\"{text.Replace("\"", "\"\"")}\",\"{tr.Replace("\"", "\"\"")}\",{sw.ElapsedMilliseconds},\"参考：{reference.Replace("\"", "\"\"")}\"");
            continue;
        }
        if (missing.Length > 0) fails++;
        Console.WriteLine($"{(missing.Length > 0 ? "✗" : "✓")} {sw.ElapsedMilliseconds,5}ms  {text}  →  {tr}{(missing.Length > 0 ? "   缺少: " + string.Join(", ", missing) : "")}");
        sb.AppendLine($"\"{text.Replace("\"", "\"\"")}\",\"{tr.Replace("\"", "\"\"")}\",{sw.ElapsedMilliseconds},\"{string.Join(" ", missing)}\"");
    }
    File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
    PrintPercentiles("翻译耗时", latencies);
    Console.WriteLine($"关键词检查未通过：{fails}/{corpus.Count - manual}" + (manual > 0 ? $"，另有 {manual} 句需人工核对" : "") + $"。结果：{outPath}");
    return 0;
}

async Task<int> RunSynth(string corpusPath, string outDir, string voice)
{
    var (_, svc) = Services();
    Directory.CreateDirectory(outDir);
    var corpus = LoadCorpus(corpusPath);
    int i = 0;
    foreach (var (text, _) in corpus)
    {
        i++;
        var samples = new List<float>();
        var vi = VoiceCatalog.Find(voice);
        await using var tts = svc.PrepareTts(VoiceCatalog.Resolve(voice, 1.0, VoiceStyle.Standard, "", cfg.DashScope.TtsModel, vi?.Language ?? (voice.Contains("loong") ? "en" : "zh")));
        await tts.SpeakAsync(text, samples.AddRange, CancellationToken.None);
        // 前后各留 0.3 秒静音，转成 16 kHz 单声道
        var dm = new MonoDownmixer(tts.SampleRate, 1);
        var pad = new float[tts.SampleRate * 3 / 10];
        var mono = dm.Process(pad.Concat(samples).Concat(pad).ToArray(), out _);
        var path = Path.Combine(outDir, $"{i:D3}.wav");
        using (var w = new WaveFileWriter(path, new WaveFormat(16000, 16, 1)))
            w.Write(PcmConvert.FloatToPcm16(mono));
        File.WriteAllText(Path.ChangeExtension(path, ".txt"), text);
        Console.WriteLine($"{path}  {text}");
    }
    return 0;
}

async Task<int> RunPipeline(string wavDir, bool fast)
{
    var useVad = Flag("--vad");
    var (glossary, svc) = Services();
    var isSend = direction.From == cfg.Languages.Speak;
    var rate = svc.TtsSampleRate;
    var usage = new UsageMeter(cfg.Budget);
    svc.Charged += usage.Add;
    var player = new SpeechQueuePlayer(rate, 1, rate) { MaxSlotAgeSeconds = 60 };
    var ch = new TranslationChannel(new ChannelOptions
    {
        Name = isSend ? "发送" : "接收",
        Direction = direction,
        AsrModel = isSend ? cfg.Send.AsrModel : cfg.Receive.AsrModel,
        Incoming = !isSend,
        AsrLanguageHint = isSend ? direction.From
            : Qwen3AsrRealtimeSession.Handles(cfg.Receive.AsrModel) || Qwen3AsrFlashSession.Handles(cfg.Receive.AsrModel) ? null : direction.From,
        AsrContext = cfg.DashScope.UseGlossaryAsAsrContext ? glossary.AsrContextFor(direction) : null,
        PreviewAsrModel = isSend && !Flag("--no-preview") ? cfg.Send.PreviewAsrModel : null,
        PreviewHotwords = cfg.DashScope.UseAsrHotwords ? glossary.HotwordsFor(direction) : null,
        FilterBackchannel = !isSend && cfg.Receive.SkipBackchannel,
        LowConfidencePrefix = isSend ? "" : cfg.Receive.PrefixFor(direction.To),
        Tts = isSend ? cfg.Send.ToTts(cfg.DashScope.TtsModel, direction.To) : cfg.Receive.ToTts(cfg.DashScope.TtsModel, direction.To),
        SkipIfAlreadyTarget = !isSend,
        KeepSingleWords = isSend ? null : glossary.SingleWordTerms(direction),
        CheckMainLanguage = !isSend && cfg.Receive.AsrEnglishCheck && Qwen3AsrRealtimeSession.Handles(cfg.Receive.AsrModel),
        // 1.0.5 接收方向提速（--no-spec / --no-quick 关掉做对比；快查不用本机快取，结果可重复）
        Speculate = !isSend && useVad && !Flag("--no-spec"),
        MaxSpeculations = int.Parse(Opt("--max-spec", cfg.Receive.MaxSpeculationsPerUtterance.ToString())),
        Quick = !isSend && !Flag("--no-quick") ? new QuickTranslations(glossary, null) { Direction = direction } : null,
        ClipCache = !isSend && !Flag("--no-quick") ? new SpeechClipCache() : null,
    }, svc, player, usage);
    if (cfg.DashScope.UseAsrHotwords && (isSend ? cfg.Send.AsrModel : cfg.Receive.AsrModel).StartsWith("fun-asr"))
        ch.Options.AsrVocabularyId = await svc.EnsureVocabularyAsync(glossary.HotwordsFor(direction), direction.From);

    var outDir = Path.Combine(wavDir, "out");
    Directory.CreateDirectory(outDir);
    var csv = new LatencyCsv(Path.Combine(outDir, $"latency-{DateTime.Now:yyyyMMdd-HHmmss}.csv"));
    var records = new List<LatencyRecord>();
    TaskCompletionSource<LatencyRecord>? waiting = null;
    ch.Completed += r => { csv.Append(r); records.Add(r); waiting?.TrySetResult(r); };
    var showPartials = Flag("--partials");
    // --drafts：打开边听边出译文，打印每版草稿和终稿出现的时间（从开始说话算起）
    var speaking = new Stopwatch();
    ch.Options.Drafts = !isSend && Flag("--drafts");
    ch.Subtitle += e =>
    {
        if (ch.Options.Drafts && e.Kind == SubtitleKind.Draft) Console.WriteLine($"   +{speaking.Elapsed.TotalSeconds:F1}s 草稿 {e.Text}｜{e.Tail}");
        if (ch.Options.Drafts && e.Kind == SubtitleKind.Translation) Console.WriteLine($"   +{speaking.Elapsed.TotalSeconds:F1}s 终稿 {e.Text}");
        if (e.Kind is SubtitleKind.Error or SubtitleKind.Dropped) Console.WriteLine($"   ! {e.Text}");
        else if (showPartials && e.Kind is SubtitleKind.Partial) Console.WriteLine($"   … {e.Text}［{e.Tail}］");
        else if (showPartials && e.Kind is SubtitleKind.Source) Console.WriteLine($"   = {e.Text}");
    };
    string? currentName = null;
    player.SlotEnded += s =>
    {
        if (s.History.Count == 0 || currentName == null) return;
        using var w = new WaveFileWriter(Path.Combine(outDir, currentName), new WaveFormat(rate, 16, 1));
        foreach (var c in s.History) w.Write(PcmConvert.FloatToPcm16(c));
    };

    using var stop = new CancellationTokenSource();
    var pump = Task.Run(async () =>
    {
        var buf = new float[rate / 50];
        while (!stop.IsCancellationRequested) { player.Read(buf, 0, buf.Length); await Task.Delay(20); }
    });

    // --vad：和软件里一样用语音检测切句（含停顿信号、推测翻译），按真实速度推流，前后补静音
    VadSegmenter? vad = null;
    if (useVad)
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GameVoiceTranslator.sln"))) root = Path.GetDirectoryName(root);
        vad = new VadSegmenter(VoiceDetectorFactory.Create(cfg.Vad, root ?? AppContext.BaseDirectory, Console.WriteLine), cfg.Vad)
        {
            PauseMs = Math.Clamp(cfg.Receive.SpeculateAfterSilenceMs, 64, Math.Max(64, cfg.Vad.EndSilenceMs - 64)),
        };
        vad.SpeechStart += pre => { speaking.Restart(); ch.BeginUtterance(pre); };
        vad.SpeechAudio += a => ch.PushAudio(a);
        vad.SpeechPause += ms => ch.SpeechPaused(ms);
        vad.SpeechResume += () => ch.SpeechResumed();
        vad.SpeechEnd += () => ch.EndUtterance();
    }

    var files = Directory.GetFiles(wavDir, "*.wav").OrderBy(f => f).ToList();
    if (int.TryParse(Opt("--limit", "0"), out var lim) && lim > 0) files = files.Take(lim).ToList();
    foreach (var file in files)
    {
        currentName = Path.GetFileName(file);
        var samples = Load16kMono(file);
        waiting = new TaskCompletionSource<LatencyRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (vad != null)
        {
            int before = records.Count, ends = 0;
            void OnEnd() => ends++;
            vad.SpeechEnd += OnEnd;
            var padded = new float[4800].Concat(samples).Concat(new float[24000]).ToArray(); // 前 0.3 秒、后 1.5 秒静音
            for (int off = 0; off < padded.Length; off += 512)
            {
                vad.Push(padded.AsSpan(off, Math.Min(512, padded.Length - off)));
                if (off % 1536 == 0) await Task.Delay(96); // 每 3 帧（96 ms）等一次，接近真实速度
            }
            vad.ForceEnd();
            vad.SpeechEnd -= OnEnd;
            var deadline = Stopwatch.StartNew();
            while (records.Count - before < ends && deadline.ElapsedMilliseconds < 30000) await Task.Delay(20);
            if (ends == 0) { Console.WriteLine($"{currentName}: 没检测到说话"); continue; }
            foreach (var rv in records.Skip(before).ToList())
            {
                Console.WriteLine($"{currentName}: {rv}  说完→出声 {rv.SpeechEndToPlayMs:F0} ms");
                Console.WriteLine($"   识别：{rv.Source}");
                Console.WriteLine($"   译文：{rv.Translation}");
            }
            continue;
        }
        ch.BeginUtterance(ReadOnlySpan<float>.Empty);
        for (int off = 0; off < samples.Length; off += 1600)
        {
            ch.PushAudio(samples.AsSpan(off, Math.Min(1600, samples.Length - off)));
            if (!fast) await Task.Delay(100);
        }
        ch.EndUtterance();
        var done = await Task.WhenAny(waiting.Task, Task.Delay(30000));
        if (done != waiting.Task) { Console.WriteLine($"{currentName}: 超时"); continue; }
        var r = waiting.Task.Result;
        var expected = Path.ChangeExtension(file, ".txt");
        Console.WriteLine($"{currentName}: {r}");
        if (File.Exists(expected)) Console.WriteLine($"   参考：{File.ReadAllText(expected).Trim()}");
        Console.WriteLine($"   识别：{r.Source}");
        Console.WriteLine($"   译文：{r.Translation}");
    }
    stop.Cancel();
    await pump;

    Console.WriteLine("结果：" + string.Join("，", records.GroupBy(r => r.Outcome).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
    var ok = records.Where(r => r.Outcome == "done").ToList();
    PrintPercentiles("句末→识别完成", ok.Select(r => r.EndToAsrMs ?? 0).ToList());
    PrintPercentiles("句末→翻译完成", ok.Select(r => r.EndToMtMs ?? 0).ToList());
    PrintPercentiles("句末→合成首包", ok.Select(r => r.EndToTtsFirstMs ?? 0).ToList());
    PrintPercentiles("句末→开始播放", ok.Select(r => r.EndToPlayMs ?? 0).ToList());
    PrintPercentiles("真正说完→开始播放", ok.Select(r => r.SpeechEndToPlayMs ?? 0).ToList());
    PrintPercentiles("快查的句子 说完→开始播放", ok.Where(r => r.Quick != "").Select(r => r.SpeechEndToPlayMs ?? 0).ToList());
    int hits = records.Count(r => r.Speculation == "hit"), tried = records.Count(r => r.Speculation is "hit" or "miss");
    Console.WriteLine($"推测翻译：用上 {hits}/{tried} 句，一共多发 {records.Sum(r => r.Speculations)} 次；快查 {ok.Count(r => r.Quick != "")} 句");
    Console.WriteLine(usage);
    Console.WriteLine($"译音与延迟明细：{outDir}");
    return 0;
}

// 依次尝试候选接口地址，找出这把 Key 能用的识别、翻译、合成入口
async Task<int> Probe()
{
    var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key");
    var glossary = TermStore.LoadActive(cfg);
    string[] httpBases = { "https://dashscope.aliyuncs.com/compatible-mode/v1", "https://maas.qianwenaiapi.com/compatible-mode/v1", "https://cn-beijing.maas.qianwenaiapi.com/compatible-mode/v1" };
    string[] wsUrls = { "wss://dashscope.aliyuncs.com/api-ws/v1/inference", "wss://cn-beijing.maas.qianwenaiapi.com/api-ws/v1/inference", "wss://maas.qianwenaiapi.com/api-ws/v1/inference" };

    string? goodHttp = null, goodWs = null;
    foreach (var b in httpBases)
    {
        var dc = Clone(cfg.DashScope); dc.CompatibleBaseUrlOverride = b;
        var sw = Stopwatch.StartNew();
        try
        {
            var r = await new QwenTranslator(dc, key, glossary).TranslateAsync("左边二楼有两个人，别开枪", Direction.ZhToEn, Array.Empty<string>(), CancellationToken.None);
            Console.WriteLine($"✓ 翻译 {b}  {sw.ElapsedMilliseconds}ms  → {r.Text}");
            goodHttp ??= b;
        }
        catch (Exception ex) { Console.WriteLine($"✗ 翻译 {b}  {Short(ex.Message)}"); }
    }
    foreach (var u in wsUrls)
    {
        var dc = Clone(cfg.DashScope); dc.WebSocketUrlOverride = u;
        var sw = Stopwatch.StartNew();
        try
        {
            int bytes = 0;
            await using var tts = CosyVoiceSession.Prepare(dc, key, cfg.Send.ToTts(dc.TtsModel));
            await tts.SpeakAsync("Two on the left, second floor. Don't shoot.", s => bytes += s.Length, CancellationToken.None);
            Console.WriteLine($"✓ 合成 {u}  {sw.ElapsedMilliseconds}ms  {bytes / (double)dc.TtsSampleRate:F1}s 音频");
            sw.Restart();
            await using var asr = FunAsrSession.Start(dc, key, new AsrRequest("zh"));
            asr.Push(new float[16000]);
            var text = await asr.FinishAsync(CancellationToken.None);
            Console.WriteLine($"✓ 识别 {u}  {sw.ElapsedMilliseconds}ms（静音测试，结果“{text}”）");
            goodWs ??= u;
        }
        catch (Exception ex) { Console.WriteLine($"✗ 语音 {u}  {Short(ex.Message)}"); }
    }
    if (goodHttp != null && goodWs != null)
    {
        cfg.DashScope.CompatibleBaseUrlOverride = goodHttp == httpBases[0] ? "" : goodHttp;
        cfg.DashScope.WebSocketUrlOverride = goodWs == wsUrls[0] ? "" : goodWs;
        cfg.Save();
        Console.WriteLine($"已写入配置：翻译 {goodHttp}，语音 {goodWs}");
        return 0;
    }
    return 4;

    static DashScopeConfig Clone(DashScopeConfig c) => System.Text.Json.JsonSerializer.Deserialize<DashScopeConfig>(
        System.Text.Json.JsonSerializer.Serialize(c, AppConfig.JsonOptions), AppConfig.JsonOptions)!;
    static string Short(string s) => s.Length > 220 ? s[..220] + "…" : s;
}

// 往虚拟线的输入端放 1 kHz 测试音，同时从输出端录音，确认声音能穿过去
static async Task<int> CableTest(string renderName, string captureName)
{
    using var mixer = new OutputMixer(DeviceCatalog.FindRender(renderName));
    using var cap = new CaptureSource(DeviceCatalog.FindCapture(captureName));
    var tone = new NAudio.Wave.SampleProviders.SignalGenerator(mixer.SampleRate, mixer.Channels)
    {
        Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin, Frequency = 1000, Gain = 0.25,
    };
    float peak = -120f;
    cap.Data += s => { var p = PcmConvert.PeakDb(s); if (p > peak) peak = p; };
    cap.Start();
    await Task.Delay(300);
    float silence = peak;
    peak = -120f;
    mixer.AddInput(tone);
    mixer.Start();
    await Task.Delay(1200);
    Console.WriteLine($"{mixer.DeviceName}（{mixer.SampleRate} Hz/{mixer.Channels}ch） → {cap.DeviceName}（{cap.SampleRate} Hz/{cap.Channels}ch）");
    Console.WriteLine($"  放音前峰值 {silence:F1} dBFS，放音时峰值 {peak:F1} dBFS → {(peak > -20 ? "通过" : "未检测到测试音")}");
    return peak > -20 ? 0 : 3;
}

static float[] Load16kMono(string path)
{
    using var reader = new AudioFileReader(path);
    var all = new List<float>();
    var buf = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
    int n;
    while ((n = reader.Read(buf, 0, buf.Length)) > 0) all.AddRange(buf.AsSpan(0, n).ToArray());
    var dm = new MonoDownmixer(reader.WaveFormat.SampleRate, reader.WaveFormat.Channels);
    return dm.Process(all.ToArray(), out _);
}

static void PrintPercentiles(string label, List<double> values)
{
    if (values.Count == 0) { Console.WriteLine($"{label}：无数据"); return; }
    var s = values.OrderBy(v => v).ToList();
    double P(double q) => s[(int)Math.Min(s.Count - 1, Math.Floor(q * s.Count))];
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label}：P50 {P(0.5):F0} ms，P95 {P(0.95):F0} ms，最大 {s[^1]:F0} ms（{s.Count} 条）"));
}

static void PrintUsage() => Console.WriteLine("""
用法：
  GVT.Replay devices
  GVT.Replay mt    <corpus.tsv> [--dir zh2en|en2zh] [--translator mt|llm]
  GVT.Replay regress [--runs 2] [--par 4] [--pack <id>] [--model <m>] [--update-baseline]
  GVT.Replay synth <corpus.tsv> --out <dir> [--voice longanyang]
  GVT.Replay run   <wav目录> [--dir zh2en|en2zh|ja2zh|zh2ko…] [--fast]
""");

// 英文音色试听包：多个引擎 / 音色 / 设计音色读同样三句开黑口语，记录首包延迟，输出 WAV 供人耳对比
async Task<int> VoiceLab(string outDir)
{
    var key = SecretStore.GetApiKey() ?? throw new InvalidOperationException("没有 API Key");
    Directory.CreateDirectory(outDir);
    string[] lines =
    {
        "Yo, two on the left, second floor. Don't push yet, wait for me.",
        "My bad, I'm down. Can you pick me up?",
        "Nice, we're good. Let's exfil together.",
    };
    var dc = cfg.DashScope;
    var custom = new VoiceCustomization(dc, key);
    var report = new StringBuilder();
    int n = 0;

    async Task Render(string label, TtsVoice v)
    {
        n++;
        var all = new List<float>();
        var firsts = new List<long>();
        try
        {
            foreach (var text in lines)
            {
                ITtsSession tts = Qwen3TtsSession.Handles(v.Model) ? new Qwen3TtsSession(dc, key, v) : CosyVoiceSession.Prepare(dc, key, v);
                await using (tts)
                {
                    if (tts is CosyVoiceSession) await Task.Delay(300); // 真实链路里合成连接已预热
                    var sw = Stopwatch.StartNew();
                    long first = -1;
                    await tts.SpeakAsync(text, s => { if (first < 0) first = sw.ElapsedMilliseconds; all.AddRange(s); }, CancellationToken.None);
                    firsts.Add(first);
                }
                all.AddRange(new float[dc.TtsSampleRate / 2]); // 句间 0.5 秒
            }
            var name = $"{n:D2} {label}.wav";
            using (var w = new WaveFileWriter(Path.Combine(outDir, name), new WaveFormat(dc.TtsSampleRate, 16, 1)))
                w.Write(PcmConvert.FloatToPcm16(all.ToArray()));
            var line = $"{name}  首包 {string.Join("/", firsts)} ms";
            Console.WriteLine(line);
            report.AppendLine(line);
        }
        catch (Exception ex)
        {
            var line = $"{n:D2} {label}：失败 {ex.Message}";
            Console.WriteLine(line);
            report.AppendLine(line);
        }
    }

    // 1) 现在用的（对照组）
    await Render("现用 Qwen-Audio-flash Andy 开黑口语", VoiceCatalog.Resolve("Andy_v3.1", 1.0, VoiceStyle.Casual, "", dc.TtsModel, "en"));
    // 2) Qwen-Audio plus 高配
    foreach (var v in new[] { "Andy_v3.1", "Brian_v3.1" })
        await Render($"Qwen-Audio-plus {v[..v.IndexOf('_')]} 开黑口语", VoiceCatalog.Resolve(v, 1.0, VoiceStyle.Casual, "", dc.TtsModel, "en") with { Model = "qwen-audio-3.1-tts-plus" });
    // 3) Qwen3-TTS 聊天型音色
    foreach (var (v, desc) in new[] { ("Ryan", "戏感真实"), ("Aiden", "美语大男孩"), ("Ethan", "阳光活力"), ("Kai", "温和"), ("Moon", "率性帅气"), ("Vincent", "沙哑烟嗓") })
        await Render($"Qwen3-TTS {v}（{desc}）", new TtsVoice("qwen3-tts-flash", v, 1.0, "en", null));
    // 4) 音色设计：用描述生成“美国玩家”声音
    var designs = new[]
    {
        ("gamerm", "设计 美国男玩家·随意沙哑", "二十出头的美国年轻男性，美式英语母语口音，声音略带沙哑，说话随意放松、语速偏快，像在和朋友开黑语音聊天，自然不做作，不是播音员。"),
        ("streamer", "设计 美国男主播·有活力", "二十五岁左右的美国男性游戏主播，美式英语母语口音，开朗有活力，语速快，语调起伏明显，说话带笑意，非常口语化。"),
        ("gamerf", "设计 美国女玩家·轻松", "二十多岁的美国年轻女性玩家，美式英语母语口音，声音清亮，语气轻松自然、略带慵懒，语速中等，像朋友之间随口聊天。"),
    };
    foreach (var (prefix, label, prompt) in designs)
    {
        try
        {
            var r = await custom.DesignAsync(prompt, lines[0], prefix, "en", VoiceCatalog.QwenAudio, CancellationToken.None);
            Console.WriteLine($"已创建设计音色 {r.VoiceId}");
            report.AppendLine($"设计音色 {label} = {r.VoiceId}");
            await Render(label, new TtsVoice(VoiceCatalog.QwenAudio, r.VoiceId, 1.0, null, null));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{label}：创建失败 {ex.Message}");
            report.AppendLine($"{label}：创建失败 {ex.Message}");
        }
    }
    File.WriteAllText(Path.Combine(outDir, "说明.txt"),
        "每个文件读同样三句：\n" + string.Join("\n", lines) + "\n\n" + report, new UTF8Encoding(true));
    Console.WriteLine($"完成：{Path.GetFullPath(outDir)}");
    return 0;
}
