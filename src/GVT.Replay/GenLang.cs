using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GVT.Core.Config;
using GVT.Core.Language;

/// <summary>
/// 加一种语言时批量生成界面文字表和术语包里的叫法：gen-lang ru ui|terms。
/// 已经有的条目不动，重跑只补缺的。生成结果没有母语者校对。
/// </summary>
static class GenLang
{
    private static readonly Regex Placeholder = new(@"\{\d+\}");
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private static readonly JsonSerializerOptions Inline = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<int> RunAsync(AppConfig cfg, string key, string code, string what)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        var name = Lang.Get(code).EnglishName;
        if (what == "ui") return await UiAsync(http, cfg, key, code, name);
        if (what == "terms") return await TermsAsync(http, cfg, key, code, name);
        Console.WriteLine("用法：gen-lang <语种> ui|terms");
        return 1;
    }

    private static async Task<int> UiAsync(HttpClient http, AppConfig cfg, string key, string code, string name)
    {
        var dir = Path.Combine("src", "GVT.Core", "Localization");
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "en.json")))!;
        var path = Path.Combine(dir, code + ".json");
        var done = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))! : new();

        var system = $"You localize the interface of a Windows app that translates game voice chat (speech recognition, translation, speech synthesis, virtual audio cables, an in-game overlay) into {name}. " +
            "Each item has an id, the Chinese original (zh) and the English version (en). " +
            $"Reply in JSON: {{\"<id>\": \"<{name} text>\"}} with every id. " +
            "Keep placeholders like {0} and every line break exactly. Keep product and model names (Cindy, Qwen, Fun-ASR, VB-Cable, Hi-Fi Cable, Discord, GitHub, Windows) as they are. " +
            "Buttons, labels and titles must stay short, because the layout is tight. Use the wording Russian or other native gamers are used to. No Chinese characters in the result.";

        for (int round = 0; round < 3; round++)
        {
            var missing = en.Keys.Where(k => !done.ContainsKey(k)).ToList();
            if (missing.Count == 0) break;
            Console.WriteLine($"第 {round + 1} 轮：还缺 {missing.Count} 条");
            var gate = new SemaphoreSlim(6);
            await Task.WhenAll(missing.Chunk(round == 0 ? 40 : 10).Select(async batch =>
            {
                await gate.WaitAsync();
                try
                {
                    var input = new JsonObject();
                    for (int i = 0; i < batch.Length; i++) input[i.ToString()] = new JsonObject { ["zh"] = batch[i], ["en"] = en[batch[i]] };
                    var reply = await HearEval.AskJsonAsync(http, cfg, key, system, input.ToJsonString(Inline));
                    for (int i = 0; i < batch.Length; i++)
                    {
                        var text = reply[i.ToString()]?.GetValue<string>();
                        if (text != null && Fits(batch[i], en[batch[i]], text)) lock (done) done[batch[i]] = text;
                    }
                }
                catch (Exception e) { Console.WriteLine("  一批失败：" + e.Message); }
                finally { gate.Release(); }
            }));
        }

        var sorted = new JsonObject();
        foreach (var k in en.Keys) if (done.TryGetValue(k, out var v)) sorted[k] = v;
        File.WriteAllText(path, sorted.ToJsonString(Readable).ReplaceLineEndings("\r\n") + "\r\n", new UTF8Encoding(false));
        var left = en.Keys.Where(k => !done.ContainsKey(k)).ToList();
        Console.WriteLine($"{path}：{sorted.Count}/{en.Count}，缺 {left.Count}");
        foreach (var k in left) Console.WriteLine($"  {k} → {en[k]}");
        return left.Count == 0 ? 0 : 1;

        static bool Fits(string zh, string english, string text)
        {
            static string Holes(string s) => string.Join(",", Placeholder.Matches(s).Select(m => m.Value).OrderBy(x => x));
            return !string.IsNullOrWhiteSpace(text) && Holes(zh) == Holes(text)
                && text.Count(c => c == '\n') == english.Count(c => c == '\n')
                && (zh == "中文" || !LanguageText.HasHan(text));
        }
    }

    private static async Task<int> TermsAsync(HttpClient http, AppConfig cfg, string key, string code, string name)
    {
        var dir = Path.Combine("src", "GVT.Core", "Terms", "Packs");
        // fps 是别的包的基础，先做，其余包看得到它用过哪些词
        var files = Directory.GetFiles(dir, "*.json").OrderBy(f => Path.GetFileNameWithoutExtension(f) == "fps" ? "" : f).ToList();
        var shared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var lines = File.ReadAllText(file).Split('\n');
            var pack = JsonNode.Parse(string.Join('\n', lines), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            var game = pack["GameEn"]?.GetValue<string>() ?? "online shooters";

            var terms = new List<(int Line, JsonObject Entry)>();
            var callouts = new List<(int Line, string En)>();
            bool inCallouts = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var text = lines[i].Trim().TrimEnd(',');
                if (text.StartsWith("\"CalloutNames\"")) { inCallouts = true; continue; }
                if (inCallouts)
                {
                    if (text == "}") inCallouts = false;
                    else if (!text.Contains($"\"{code}\"") && Regex.Match(text, "^\"(.*?)\": \\{") is { Success: true } m) callouts.Add((i, m.Groups[1].Value));
                    continue;
                }
                if (!text.StartsWith('{') || !text.EndsWith('}') || !text.Contains("\"Names\"")) continue;
                var entry = JsonNode.Parse(text)!.AsObject();
                var names = entry["Names"]!.AsObject();
                if (names.ContainsKey(code)) Claim(shared, names[code]!.GetValue<string>(), entry["En"]!.GetValue<string>());
                else terms.Add((i, entry));
            }
            if (terms.Count + callouts.Count == 0) { Console.WriteLine($"{Path.GetFileName(file)}：没有要补的"); continue; }

            var system = $"You add {name} names to the game term list of a voice chat translator for {game}. The names are used to recognize what {name}-speaking players say and to translate into {name}. " +
                "For each item, give the name " + name + " players actually say in voice chat (gamer slang is good), and up to 3 other common spoken variants. " +
                "For maps, weapons, operators and other proper names use the official " + name + " localization if the game has one, otherwise keep the Latin spelling; do not invent a transcription. " +
                "If you are not reasonably sure, use an empty string. Variants must be at least 2 characters and must not be an ordinary word that usually means something else. " +
                "Reply in JSON: {\"<id>\": {\"name\": \"...\", \"aliases\": [\"...\"]}} with every id.";
            var replies = new Dictionary<int, JsonNode>();
            var gate = new SemaphoreSlim(5);
            await Task.WhenAll(terms.Chunk(35).Select(async batch =>
            {
                await gate.WaitAsync();
                try
                {
                    var input = new JsonObject();
                    foreach (var (line, e) in batch)
                    {
                        var item = new JsonObject();
                        foreach (var field in new[] { "En", "Zh", "Category", "Note" })
                            if (e[field] is { } v) item[field] = v.GetValue<string>();
                        if (e["Names"]!["ja"] is { } ja) item["Japanese"] = ja.GetValue<string>();
                        input[line.ToString()] = item;
                    }
                    var reply = await HearEval.AskJsonAsync(http, cfg, key, system, input.ToJsonString(Inline));
                    foreach (var (line, _) in batch)
                        if (reply[line.ToString()] is JsonObject r) lock (replies) replies[line] = r;
                }
                catch (Exception e) { Console.WriteLine("  一批失败：" + e.Message); }
                finally { gate.Release(); }
            }));

            var mine = new Dictionary<string, string>(shared, StringComparer.OrdinalIgnoreCase);
            var own = Path.GetFileNameWithoutExtension(file) == "fps" ? shared : mine;
            // 先让本名占位，别名撞上别人的本名就丢掉别名
            var accepted = new Dictionary<int, string>();
            foreach (var (line, e) in terms)
            {
                var ru = replies.GetValueOrDefault(line)?["name"]?.GetValue<string>()?.Trim() ?? "";
                if (Valid(ru) && Claim(own, ru, e["En"]!.GetValue<string>())) accepted[line] = ru;
            }
            int named = 0;
            foreach (var (line, e) in terms)
            {
                if (!accepted.TryGetValue(line, out var ru)) continue;
                var en = e["En"]!.GetValue<string>();
                var aliases = (replies[line]["aliases"]?.AsArray() ?? new JsonArray())
                    .Select(a => a?.GetValue<string>()?.Trim() ?? "")
                    // 拉丁字母的别名不要：和英文那一栏重复，只会引出误匹配
                    .Where(a => a.Length >= 2 && Valid(a) && LanguageText.HasCyrillic(a) && !a.Equals(ru, StringComparison.OrdinalIgnoreCase) && Claim(own, a, en))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
                var text = lines[line];
                text = Append(text, "Names", $"\"{code}\": {Quote(ru)}");
                if (aliases.Count > 0)
                {
                    var list = $"\"{code}\": [ {string.Join(", ", aliases.Select(Quote))} ]";
                    text = text.Contains("\"Aliases\": {") ? Append(text, "Aliases", list)
                        : Regex.Replace(text, "(\"Names\": \\{[^{}]*\\})", m => $"{m.Value}, \"Aliases\": {{ {list} }}");
                }
                lines[line] = text;
                named++;
            }

            int called = 0;
            if (callouts.Count > 0)
            {
                var input = new JsonObject();
                foreach (var (line, en) in callouts) input[line.ToString()] = en;
                var reply = await HearEval.AskJsonAsync(http, cfg, key,
                    $"Each item is a short English callout a player shouts in {game}. Give what a {name}-speaking player would shout for the same thing: short, natural gamer {name}, keeping the exclamation. " +
                    "Reply in JSON: {\"<id>\": \"...\"} with every id.", input.ToJsonString(Inline));
                foreach (var (line, _) in callouts)
                {
                    var ru = reply[line.ToString()]?.GetValue<string>()?.Trim() ?? "";
                    if (!Valid(ru)) continue;
                    lines[line] = Regex.Replace(lines[line], "\\s*\\}(,?)(\\r?)$", m => $", \"{code}\": {Quote(ru)} }}{m.Groups[1].Value}{m.Groups[2].Value}");
                    called++;
                }
            }
            File.WriteAllText(file, string.Join('\n', lines), new UTF8Encoding(false));
            Console.WriteLine($"{Path.GetFileName(file)}：术语 {named}/{terms.Count}，报点 {called}/{callouts.Count}");
        }
        return 0;

        static string Quote(string s) => JsonSerializer.Serialize(s, Inline);

        static bool Valid(string s) => s.Length > 0 && !LanguageText.HasHan(s) && !LanguageText.HasKana(s) && !LanguageText.HasHangul(s);

        // 同一个俄语词不能指两样东西
        static bool Claim(Dictionary<string, string> used, string word, string en)
        {
            if (used.TryGetValue(word, out var owner)) return owner.Equals(en, StringComparison.OrdinalIgnoreCase);
            used[word] = en;
            return true;
        }

        static string Append(string line, string property, string pair)
            => Regex.Replace(line, $"(\"{property}\": \\{{[^{{}}]*?)(\\s*\\}})", m => $"{m.Groups[1].Value}, {pair}{m.Groups[2].Value}");
    }
}
