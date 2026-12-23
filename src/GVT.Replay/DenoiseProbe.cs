using System.Diagnostics;
using System.Numerics;
using System.Text;
using GVT.Core.Aliyun;
using GVT.Core.Config;
using GVT.Core.Feedback;
using GVT.Core.Pipeline;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;

/// <summary>
/// 先降噪再识别值不值：用本机录下的队友声音，比较原声和降噪后的实时识别结果。
/// 没有人工标注，参照是离线识别 qwen3-asr-flash（分别对原声和降噪声各做一次，两种参照都看）；
/// 原声识别两遍，看识别本身的波动有多大。会花几毛钱。
///   GVT.Replay denoise --model gtcrn_simple.onnx [--count 200] [--out denoise.tsv]
/// 降噪模型 GTCRN（MIT 许可）：sherpa-onnx 的 speech-enhancement-models 发布页。
/// </summary>
internal static class DenoiseProbe
{
    public static async Task<int> RunAsync(AppConfig cfg, string key, string model, int count, string outPath)
    {
        using var gtcrn = new Gtcrn(model);
        var clips = SessionReview.Sample(Log.LogDirectory, count, new Random(1), new HashSet<string>());
        Console.WriteLine($"队友录音 {clips.Count} 段");

        var audio = new List<(ReviewClip Clip, float[] Raw, float[] Clean)>();
        var rtf = new List<double>();
        foreach (var c in clips)
        {
            using var reader = new AudioFileReader(c.AudioPath);
            var pcm = new float[reader.Length / 4];
            int n = reader.Read(pcm, 0, pcm.Length);
            pcm = pcm[..n];
            var sw = Stopwatch.StartNew();
            var clean = gtcrn.Process(pcm);
            rtf.Add(sw.Elapsed.TotalMilliseconds / (n / 16.0));
            audio.Add((c, pcm, clean));
        }
        rtf.Sort();
        Console.WriteLine($"降噪耗时：每秒音频 {rtf[rtf.Count / 2] * 1000:F0} 毫秒（中位数）");

        var gate = new SemaphoreSlim(8);
        var offlineSlot = Stopwatch.StartNew();
        double nextOffline = 0;
        var offlineLock = new object();
        async Task<string> Recognize(float[] pcm, string modelName, string? lang)
        {
            for (int attempt = 0; ; attempt++)
            {
                // 离线识别按每分钟 90 次排队
                if (modelName == SessionReview.Model)
                {
                    double wait;
                    lock (offlineLock)
                    {
                        var now = offlineSlot.Elapsed.TotalMilliseconds;
                        var at = Math.Max(now, nextOffline);
                        nextOffline = at + 60000.0 / SessionReview.PerMinute(modelName);
                        wait = at - now;
                    }
                    if (wait > 0) await Task.Delay((int)wait);
                }
                await gate.WaitAsync();
                try
                {
                    await using var s = DashScopeServices.StartAsr(cfg.DashScope, key, new AsrRequest(lang) { Model = modelName }, _ => { });
                    for (int off = 0; off < pcm.Length; off += 1600) s.Push(pcm.AsSpan(off, Math.Min(1600, pcm.Length - off)));
                    return (await s.FinishAsync(CancellationToken.None)).Trim();
                }
                catch (DashScopeException ex) when (ex.Message.Contains("ASR_RESPONSE_HAVE_NO_WORDS")) { return ""; }
                catch (Exception) when (attempt < 2) { await Task.Delay(3000); }
                finally { gate.Release(); }
            }
        }

        var rows = new List<(string File, string Live, string Raw1, string Raw2, string Denoised, string RefRaw, string RefDenoised)>();
        await Task.WhenAll(audio.Select(async a =>
        {
            try
            {
                var raw1 = Recognize(a.Raw, cfg.Receive.AsrModel, null);
                var raw2 = Recognize(a.Raw, cfg.Receive.AsrModel, null);
                var den = Recognize(a.Clean, cfg.Receive.AsrModel, null);
                var refRaw = Recognize(a.Raw, SessionReview.Model, SessionReview.LanguageHint(a.Clip));
                var refDen = Recognize(a.Clean, SessionReview.Model, SessionReview.LanguageHint(a.Clip));
                var row = (a.Clip.FileName, a.Clip.Recognized, await raw1, await raw2, await den, await refRaw, await refDen);
                lock (rows) rows.Add(row);
            }
            catch (Exception ex) { Console.WriteLine($"{a.Clip.FileName}：{ex.Message}"); }
        }));

        var sb = new StringBuilder("file\tlive\traw1\traw2\tdenoised\tref_raw\tref_denoised\n");
        foreach (var r in rows.OrderBy(r => r.File))
            sb.AppendLine(string.Join('\t', new[] { r.File, r.Live, r.Raw1, r.Raw2, r.Denoised, r.RefRaw, r.RefDenoised }.Select(s => s.Replace('\t', ' ').Replace('\n', ' '))));
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));

        Console.WriteLine($"有效 {rows.Count} 段，明细写到 {outPath}");
        Score(outPath);
        return 0;
    }

    /// <summary>按明细文件算各方案的词错误率（也可单独重算：--score 明细.tsv）。</summary>
    public static void Score(string path)
    {
        var rows = File.ReadAllLines(path).Skip(1).Select(l => l.Split('\t')).Where(p => p.Length == 7)
            .Select(p => (File: p[0], Live: p[1], Raw1: p[2], Raw2: p[3], Denoised: p[4], RefRaw: p[5], RefDenoised: p[6])).ToList();
        var groups = new (string Name, List<(string File, string Live, string Raw1, string Raw2, string Denoised, string RefRaw, string RefDenoised)> Rows,
            Func<(string File, string Live, string Raw1, string Raw2, string Denoised, string RefRaw, string RefDenoised), string> Ref)[]
        {
            ("参照=离线识别原声", rows, r => r.RefRaw),
            ("参照=离线识别降噪声", rows, r => r.RefDenoised),
            ("两个参照一致的句子", rows.Where(r => Edits(r.RefRaw, r.RefDenoised).Edits == 0).ToList(), r => r.RefRaw),
        };
        foreach (var (name, set, pick) in groups)
        {
            double Wer(Func<(string File, string Live, string Raw1, string Raw2, string Denoised, string RefRaw, string RefDenoised), string> hyp)
            {
                int edits = 0, words = 0;
                foreach (var r in set)
                {
                    var (e, w) = Edits(pick(r), hyp(r));
                    edits += e;
                    words += w;
                }
                return edits * 100.0 / Math.Max(1, words);
            }
            int right = set.Count(r => Edits(pick(r), r.Raw1).Edits == 0);
            int brokeDen = set.Count(r => Edits(pick(r), r.Raw1).Edits == 0 && Edits(pick(r), r.Denoised).Edits > 0);
            int brokeRaw = set.Count(r => Edits(pick(r), r.Raw1).Edits == 0 && Edits(pick(r), r.Raw2).Edits > 0);
            int fixedDen = set.Count(r => Edits(pick(r), r.Raw1).Edits > 0 && Edits(pick(r), r.Denoised).Edits == 0);
            int fixedRaw = set.Count(r => Edits(pick(r), r.Raw1).Edits > 0 && Edits(pick(r), r.Raw2).Edits == 0);
            Console.WriteLine($"{name}（{set.Count} 段）：词错误率 原声 {Wer(r => r.Raw1):F1}%（再识别一遍 {Wer(r => r.Raw2):F1}%）→ 降噪后 {Wer(r => r.Denoised):F1}%");
            Console.WriteLine($"  原声识别对的 {right} 句里，降噪后变错 {brokeDen}（原声再识别一遍变错 {brokeRaw}）；原来错、降噪后对了 {fixedDen}（再识别一遍对了 {fixedRaw}）");
        }
    }
    private static (int Edits, int Words) Edits(string reference, string hyp)
    {
        var x = SessionReview.Tokens(reference).Select(t => t.Key).ToList();
        var y = SessionReview.Tokens(hyp).Select(t => t.Key).ToList();
        var d = new int[x.Count + 1, y.Count + 1];
        for (int i = 0; i <= x.Count; i++) d[i, 0] = i;
        for (int j = 0; j <= y.Count; j++) d[0, j] = j;
        for (int i = 1; i <= x.Count; i++)
            for (int j = 1; j <= y.Count; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (x[i - 1] == y[j - 1] ? 0 : 1));
        return (d[x.Count, y.Count], x.Count);
    }

    /// <summary>GTCRN 流式降噪：512 点帧、256 点步长，逐帧推理并带着缓存。</summary>
    private sealed class Gtcrn : IDisposable
    {
        private readonly InferenceSession _session;
        private readonly int _nfft, _hop;
        private readonly float[] _window;

        public Gtcrn(string path)
        {
            _session = new InferenceSession(path, new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 });
            var meta = _session.ModelMetadata.CustomMetadataMap;
            _nfft = meta.TryGetValue("n_fft", out var n) ? int.Parse(n) : 512;
            _hop = meta.TryGetValue("hop_length", out var h) ? int.Parse(h) : 256;
            var type = meta.GetValueOrDefault("window_type", "hann_sqrt");
            _window = Enumerable.Range(0, _nfft).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / _nfft))).ToArray();
            if (type.Contains("sqrt")) _window = _window.Select(w => MathF.Sqrt(w)).ToArray();
            Console.WriteLine($"降噪模型：n_fft {_nfft}，步长 {_hop}，窗 {type}，输入 {string.Join("、", _session.InputNames)}");
        }

        public float[] Process(float[] x)
        {
            int pad = _nfft / 2;
            var padded = new float[x.Length + 2 * pad];
            x.CopyTo(padded, pad);
            for (int i = 0; i < pad; i++)
            {
                padded[pad - 1 - i] = x[Math.Min(i + 1, x.Length - 1)];
                padded[pad + x.Length + i] = x[Math.Max(0, x.Length - 2 - i)];
            }
            var y = new float[padded.Length];
            var norm = new float[padded.Length];

            var names = _session.InputNames;
            var caches = names.Skip(1)
                .Select(k => _session.InputMetadata[k].Dimensions.Select(d => Math.Max(1, d)).ToArray())
                .Select(shape => new DenseTensor<float>(shape)).ToList();
            var buf = new Complex[_nfft];
            int bins = _nfft / 2 + 1;
            for (int start = 0; start + _nfft <= padded.Length; start += _hop)
            {
                for (int i = 0; i < _nfft; i++) buf[i] = padded[start + i] * _window[i];
                Fft(buf, inverse: false);
                var mix = new DenseTensor<float>(new[] { 1, bins, 1, 2 });
                for (int k = 0; k < bins; k++) { mix[0, k, 0, 0] = (float)buf[k].Real; mix[0, k, 0, 1] = (float)buf[k].Imaginary; }
                var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(names[0], mix) };
                for (int c = 0; c < caches.Count; c++) inputs.Add(NamedOnnxValue.CreateFromTensor(names[c + 1], caches[c]));
                using var results = _session.Run(inputs);
                var list = results.ToList();
                var enh = list[0].AsTensor<float>();
                for (int k = 0; k < bins; k++) buf[k] = new Complex(enh[0, k, 0, 0], enh[0, k, 0, 1]);
                for (int k = bins; k < _nfft; k++) buf[k] = Complex.Conjugate(buf[_nfft - k]);
                Fft(buf, inverse: true);
                for (int i = 0; i < _nfft; i++)
                {
                    y[start + i] += (float)buf[i].Real * _window[i];
                    norm[start + i] += _window[i] * _window[i];
                }
                for (int c = 0; c < caches.Count; c++) caches[c] = list[c + 1].AsTensor<float>().ToDenseTensor();
            }

            var result = new float[x.Length];
            for (int i = 0; i < x.Length; i++)
                result[i] = norm[pad + i] > 1e-8f ? Math.Clamp(y[pad + i] / norm[pad + i], -1f, 1f) : 0;
            return result;
        }

        private static void Fft(Complex[] a, bool inverse)
        {
            int n = a.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) (a[i], a[j]) = (a[j], a[i]);
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                var step = Complex.FromPolarCoordinates(1, (inverse ? 2 : -2) * Math.PI / len);
                for (int i = 0; i < n; i += len)
                {
                    var w = Complex.One;
                    for (int k = 0; k < len / 2; k++)
                    {
                        var u = a[i + k];
                        var v = a[i + k + len / 2] * w;
                        a[i + k] = u + v;
                        a[i + k + len / 2] = u - v;
                        w *= step;
                    }
                }
            }
            if (inverse) for (int i = 0; i < n; i++) a[i] /= n;
        }

        public void Dispose() => _session.Dispose();
    }
}
