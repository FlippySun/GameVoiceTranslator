using GVT.Core.Language;

namespace GVT.Core.Config;

/// <summary>一次合成所需的全部参数。</summary>
public sealed record TtsVoice(string Model, string Voice, double Rate, string? LanguageHint, string? Instruction, int Volume = 50);

public enum VoiceStyle
{
    /// <summary>开黑口语：放松、自然，像和朋友语音聊天（默认）。</summary>
    Casual,
    /// <summary>冷静报点：清楚、简短、语速快。</summary>
    Callout,
    /// <summary>标准：不加风格指令，即音色原本的播音风格。</summary>
    Standard,
}

public sealed record VoiceInfo(string Id, string Model, string Name, string Description, string Language, bool SupportsStyle, bool IsClone = false, string Version = "")
{
    /// <summary>界面上显示的名字和描述（按当前界面语言）。</summary>
    public string DisplayName => GVT.Core.Localization.Loc.T(Name);
    public string DisplayDescription => GVT.Core.Localization.Loc.T(Description);
}

/// <summary>
/// 可选音色。qwen-audio-3.1-tts-flash 与 CosyVoice 走同一套接口，但支持用自然语言指令控制说话风格，
/// 听起来更像真人聊天；CosyVoice v3 的英文音色偏“营销播报”，保留作对比。
/// </summary>
public static class VoiceCatalog
{
    public const string QwenAudio = "qwen-audio-3.1-tts-flash";
    /// <summary>音质更好、慢一点：“个人音色”默认用它（说英文时和本人的声纹相似度 0.40，flash 0.31）。</summary>
    public const string QwenAudioPlus = "qwen-audio-3.1-tts-plus";
    public const string CosyV3 = "cosyvoice-v3-flash";
    public const string Qwen3 = "qwen3-tts-flash";

    // 2026-12-24 实测：下面这几个和 Qwen3、个人音色都能说日语、韩语（回识别准确，首包 0.3–1 秒）
    public const string NagiJa = "qwen-audio-3.1-tts-flash-nagi_ja";
    public const string HaneulKo = "qwen-audio-3.1-tts-flash-haneul_ko";
    // 2026-12-30 实测：俄语男声；多语言音色、Qwen3 和个人音色也能说俄语（回识别一字不差）
    public const string VeterRu = "qwen-audio-3.1-tts-flash-veter_ru";
    private static readonly string[] Multilingual = ["longanhuan_v3.1", "longanlingxin_v3.1", "longanfengyue_v3.1", "xunanchuan_v3.1"];

    private static IEnumerable<VoiceInfo> MultilingualIn(string lang) =>
    [
        new("xunanchuan_v3.1", QwenAudio, "许南川", "多语言男声", lang, true),
        new("longanhuan_v3.1", QwenAudio, "龙安欢", "多语言女声", lang, true),
        new("longanlingxin_v3.1", QwenAudio, "龙安灵心", "多语言女声", lang, true),
        new("longanfengyue_v3.1", QwenAudio, "龙安风悦", "多语言女声", lang, true),
    ];

    private static IEnumerable<VoiceInfo> Qwen3In(string lang) =>
    [
        new("Ryan", Qwen3, "Ryan", "Qwen3 · 男声", lang, false),
        new("Ethan", Qwen3, "Ethan", "Qwen3 · 阳光活力男声", lang, false),
    ];

    public static readonly IReadOnlyList<VoiceInfo> Japanese =
    [
        new(NagiJa, QwenAudio, "Nagi（凪）", "日语男声", Lang.Ja, true),
        .. MultilingualIn(Lang.Ja),
        .. Qwen3In(Lang.Ja),
    ];

    public static readonly IReadOnlyList<VoiceInfo> Korean =
    [
        new(HaneulKo, QwenAudio, "Haneul（하늘）", "韩语男声", Lang.Ko, true),
        .. MultilingualIn(Lang.Ko),
        .. Qwen3In(Lang.Ko),
    ];

    public static readonly IReadOnlyList<VoiceInfo> Russian =
    [
        new(VeterRu, QwenAudio, "Veter（Ветер）", "俄语男声", Lang.Ru, true),
        .. MultilingualIn(Lang.Ru),
        .. Qwen3In(Lang.Ru),
    ];

    /// <summary>某种语言的系统音色。</summary>
    public static IReadOnlyList<VoiceInfo> SystemVoices(string language) => language switch
    {
        Lang.En => English,
        Lang.Ja => Japanese,
        Lang.Ko => Korean,
        Lang.Ru => Russian,
        _ => Chinese,
    };

    public static string DefaultVoice(string language) => language switch
    {
        Lang.En => "Andy_v3.1",
        Lang.Ja => NagiJa,
        Lang.Ko => HaneulKo,
        Lang.Ru => VeterRu,
        _ => "longanyang_v3.1",
    };

    public static IReadOnlyList<string> DefaultSpeakerVoices(string language) => language switch
    {
        Lang.En => ["Andy_v3.1", "Brian_v3.1", "Cally_v3.1", "Luca_v3.1"],
        Lang.Ja => [NagiJa, "xunanchuan_v3.1", "longanhuan_v3.1", "longanlingxin_v3.1"],
        Lang.Ko => [HaneulKo, "xunanchuan_v3.1", "longanhuan_v3.1", "longanlingxin_v3.1"],
        Lang.Ru => [VeterRu, "xunanchuan_v3.1", "longanhuan_v3.1", "longanlingxin_v3.1"],
        _ => ["longanyang_v3.1", "longhan_v3.1", "longanzhi_v3.1", "longhuohuo_v3.1"],
    };

    /// <summary>这个音色能不能说这种语言。复刻音色中英日韩俄都能说；设计的音色只支持中英。认不出的音色当作能说（按用户自己填的来）。</summary>
    public static bool Speaks(string voiceId, string language)
    {
        var id = PlatformId(voiceId);
        if (Custom.FirstOrDefault(v => string.Equals(PlatformId(v.Id), id, StringComparison.OrdinalIgnoreCase)) is { } mine)
            return IsNativeOption(voiceId) ? language == Lang.En : mine.IsClone || mine.Language == language || mine.Language is Lang.En or Lang.Zh && language is Lang.En or Lang.Zh;
        if (Multilingual.Contains(id, StringComparer.OrdinalIgnoreCase)) return true;
        var lists = new[] { (Lang.En, English), (Lang.Zh, Chinese), (Lang.Ja, Japanese), (Lang.Ko, Korean), (Lang.Ru, Russian) }
            .Where(l => l.Item2.Any(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase))).Select(l => l.Item1).ToList();
        return lists.Count == 0 || lists.Contains(language);
    }

    public static readonly IReadOnlyList<VoiceInfo> English = new List<VoiceInfo>
    {
        new("Ryan", Qwen3, "Ryan", "Qwen3 · 美式男声 · 戏感真实", "en", false),
        new("Aiden", Qwen3, "Aiden", "Qwen3 · 美语大男孩", "en", false),
        new("Ethan", Qwen3, "Ethan", "Qwen3 · 阳光活力男声", "en", false),
        new("Kai", Qwen3, "Kai", "Qwen3 · 温和男声", "en", false),
        new("Moon", Qwen3, "Moon", "Qwen3 · 率性帅气男声", "en", false),
        new("Vincent", Qwen3, "Vincent", "Qwen3 · 沙哑烟嗓男声", "en", false),
        new("Andy_v3.1", QwenAudio, "Andy", "美式男声 · 年轻随和", "en", true),
        new("Brian_v3.1", QwenAudio, "Brian", "美式男声 · 低沉稳重", "en", true),
        new("David_v3.1", QwenAudio, "David", "美式男声 · 成熟", "en", true),
        new("Eric_v3.1", QwenAudio, "Eric", "英式男声", "en", true),
        new("Luca_v3.1", QwenAudio, "Luca", "英式男声 · 年轻", "en", true),
        new("Cally_v3.1", QwenAudio, "Cally", "美式女声 · 年轻", "en", true),
        new("Abby_v3.1", QwenAudio, "Abby", "美式女声", "en", true),
        new("Ava_v3.1", QwenAudio, "Ava", "美式女声 · 成熟", "en", true),
        new("Luna_v3.1", QwenAudio, "Luna", "英式女声", "en", true),
        new("loongandy_v3", CosyV3, "Andy（旧版）", "美式男声 · 播报腔，较正式", "en", false),
    };

    public static readonly IReadOnlyList<VoiceInfo> Chinese = new List<VoiceInfo>
    {
        new("longanyang_v3.1", QwenAudio, "龙安洋", "阳光大男孩", "zh", true),
        new("longhuohuo_v3.1", QwenAudio, "龙火火", "顽皮少年音", "zh", true),
        new("longanzhi_v3.1", QwenAudio, "龙安智", "睿智轻熟男", "zh", true),
        new("longhan_v3.1", QwenAudio, "龙寒", "温暖男声", "zh", true),
        new("longxing_v3.1", QwenAudio, "龙星", "温婉邻家女", "zh", true),
        new("longhua_v3.1", QwenAudio, "龙华", "元气甜美女", "zh", true),
        new("longanyang", CosyV3, "龙安洋（旧版）", "阳光大男孩 · CosyVoice", "zh", false),
    };

    /// <summary>账号里通过音色设计 / 声音复刻创建的音色（启动时从配置载入）。</summary>
    public static List<VoiceInfo> Custom { get; } = new();

    /// <summary>个人音色“母语发音版”这个选项的 ID 后缀：同一个复刻音色，合成时按母语者发音。平台上的音色 ID 是去掉后缀的部分。</summary>
    public const string NativeSuffix = "#native";

    public static bool IsNativeOption(string id) => id.EndsWith(NativeSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>选项 ID 对应的平台音色 ID。</summary>
    public static string PlatformId(string id) => IsNativeOption(id) ? id[..^NativeSuffix.Length] : id;

    public static void LoadCustom(AppConfig cfg)
    {
        Custom.Clear();
        var all = cfg.CustomVoices.Where(c => !string.IsNullOrWhiteSpace(c.Id)).ToList();
        // 旧方式录的（经典版）和分段录的（高保真版、母语发音版）可以同时留着
        foreach (var c in all.OrderBy(c => !c.IsClone ? 2 : c.SampleVersion >= 2 ? 0 : 1)) // 高保真版、母语发音版、经典版，然后是设计的音色
        {
            if (!c.IsClone)
            {
                Custom.Add(new VoiceInfo(c.Id, c.Model, c.Name, c.Description, c.Language, c.Model.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase)));
                continue;
            }
            // 复刻音色（“个人音色”）不带风格指令：实测“开黑口语”指令会把它拉向一个通用的玩家声音，
            // 英文和本人声纹的相似度 flash 0.31→0.23、plus 0.40→0.21（docs/research/voice-clone.md 第 10 节）
            bool plus = string.Equals(c.Model, QwenAudioPlus, StringComparison.OrdinalIgnoreCase);
            if (c.SampleVersion < 2)
            {
                Custom.Add(Clone(c, c.Id, "经典版", plus ? "早期录音生成" : "早期录音生成，响应较快"));
                continue;
            }
            Custom.Add(Clone(c, c.Id, "高保真版", plus ? "分段录音生成，还原度更高" : "分段录音生成，响应较快"));
            Custom.Add(Clone(c, c.Id + NativeSuffix, "母语发音版", "发音更接近英语母语者，音色相似度降低"));
        }

        static VoiceInfo Clone(CustomVoiceConfig c, string id, string version, string description)
            => new(id, c.Model, $"个人音色 · {version}", description, c.Language, false, true, version);
    }

    /// <summary>
    /// 英文声音列表。个人音色的几个版本只占一张卡片（版本在下方单选）：正在用哪一版就是哪一版，
    /// 否则是上次选的那版，都没有就用高保真版（没录过高保真版才是经典版）。
    /// </summary>
    public static IEnumerable<VoiceInfo> EnglishCards(SendConfig send)
    {
        var mine = Custom.Where(v => v.IsClone).ToList();
        var chosen = mine.FirstOrDefault(v => v.Id == send.Voice) ?? mine.FirstOrDefault(v => v.Id == send.CloneVoice) ?? mine.FirstOrDefault();
        var card = chosen == null ? Enumerable.Empty<VoiceInfo>() : new[] { chosen with { Name = "个人音色", Description = chosen.Version } };
        return card.Concat(Custom.Where(v => !v.IsClone && v.Language == "en")).Concat(English);
    }

    public static IEnumerable<VoiceInfo> ChineseAll => Custom.Where(v => v.Language == "zh").Concat(Chinese.Where(v => !v.Name.Contains("旧版")));

    /// <summary>发给队友某种语言时能选的音色。英文保持原来的个人音色卡片；日韩俄把个人音色放最前面。</summary>
    public static IEnumerable<VoiceInfo> SendCards(SendConfig send, string language)
    {
        if (language == Lang.En) return EnglishCards(send);
        var mine = Custom.Where(v => v.IsClone && !IsNativeOption(v.Id)).ToList();
        var current = send.VoiceFor(language);
        var chosen = mine.FirstOrDefault(v => v.Id == current) ?? mine.FirstOrDefault(v => v.Id == PlatformId(send.CloneVoice)) ?? mine.FirstOrDefault();
        var card = chosen == null ? Enumerable.Empty<VoiceInfo>() : new[] { chosen with { Name = "个人音色", Description = chosen.Version } };
        var designed = Custom.Where(v => !v.IsClone && Speaks(v.Id, language));
        return card.Concat(designed).Concat(language == Lang.Zh ? Chinese.Where(v => !v.Name.Contains("旧版")) : SystemVoices(language));
    }

    /// <summary>我听某种语言时能选的系统音色。</summary>
    public static IEnumerable<VoiceInfo> ReceiveCards(string language) => language == Lang.Zh ? ChineseAll : SystemVoices(language);

    public static VoiceInfo? Find(string id)
        => Custom.Concat(English).Concat(Chinese).Concat(Japanese).Concat(Korean).Concat(Russian).FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// “地道”选项：让复刻音色按母语者的发音说英文。实测长句口音评分从 6–8 升到 9 左右（10 分 = 美国本地人），短句到 6.4（和系统美式音色持平），
    /// 但和本人的声纹相似度从 0.36–0.42 掉到 0.22–0.27，所以单独做成一个选项（docs/research/voice-clone.md 第 11 节）。
    /// </summary>
    public const string NativeAccentInstruction = "Pronounce like a native English speaker.";

    public static string? InstructionFor(VoiceStyle style, string language) => (style, language) switch
    {
        (VoiceStyle.Casual, "en" or "ja" or "ko" or "ru") => "Speak casually and naturally, like a relaxed gamer talking to friends on voice chat. Not like a news anchor.",
        (VoiceStyle.Callout, "en" or "ja" or "ko" or "ru") =>"Speak like a quick, clear game callout: short, punchy and urgent, but natural.",
        (VoiceStyle.Casual, _) => "用轻松自然的口语说，像和朋友开黑聊天，不要播音腔。",
        (VoiceStyle.Callout, _) => "像打游戏报点一样，简短干脆，清楚有力。",
        _ => null,
    };

    /// <summary>根据配置组装合成参数。自定义指令优先；不支持指令的音色不带指令。</summary>
    public static TtsVoice Resolve(string voiceId, double rate, VoiceStyle style, string customInstruction, string fallbackModel, string language)
    {
        bool native = IsNativeOption(voiceId);
        var info = Find(voiceId);
        voiceId = PlatformId(voiceId);
        info ??= Find(voiceId);
        var model = info?.Model ?? fallbackModel;
        bool styleOk = info?.SupportsStyle ?? model.StartsWith("qwen-audio", StringComparison.OrdinalIgnoreCase);
        string? instruction = native && language == "en" ? NativeAccentInstruction
            : !styleOk ? null
            : !string.IsNullOrWhiteSpace(customInstruction) ? customInstruction.Trim()
            : InstructionFor(style, language);
        // qwen-audio 合成普通话或英语时不需要 language_hints（包括中文样本复刻的“个人音色”：不传时英文照样读得准，
        // 回识别错误率 3% 左右，和本人还略像一点）；说日语、韩语、俄语时要传；CosyVoice 需要；Qwen3-TTS 用它决定 language_type
        string? hint = language is Lang.Ja or Lang.Ko or Lang.Ru ||model.StartsWith("cosyvoice", StringComparison.OrdinalIgnoreCase) || model.StartsWith("qwen3-tts", StringComparison.OrdinalIgnoreCase) ? language : null;
        return new TtsVoice(model, voiceId, rate, hint, instruction);
    }
}
