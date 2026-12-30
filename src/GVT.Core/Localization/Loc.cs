using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace GVT.Core.Localization;

/// <summary>
/// 界面语言。以中文原文作为键：代码里写 T("翻译已开始")，XAML 里写 {l:T 设备与接入}；
/// 其他语言的翻译放在 Localization/&lt;语言&gt;.json（中文 → 译文）。找不到翻译时显示中文原文。
/// 切换语言时 Version 加一并触发 PropertyChanged，界面上所有绑定的文字随之刷新。
/// 只翻译界面文字；运行日志、发给模型的提示词、术语内容不翻译。
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    /// <summary>支持的界面语言（代码, 显示名）。以后加语言：放一个 &lt;代码&gt;.json，再加到这里。</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages = new[] { ("zh", "中文"), ("en", "English"), ("ja", "日本語"), ("ko", "한국어"), ("ru", "Русский") };

    private volatile Dictionary<string, string> _table = new();

    public string Language { get; private set; } = "zh";
    public bool IsChinese => Language == "zh";
    /// <summary>中文、日文用全角标点（拼接几段文字时用）。</summary>
    public bool UsesFullWidthPunctuation => Language is "zh" or "ja";

    /// <summary>每次切换语言加一（XAML 绑定靠它刷新）。</summary>
    public int Version { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>切换语言后触发（代码里生成的文字要重新生成一次）。</summary>
    public event Action? Changed;

    /// <summary>第一次打开时的默认语言：跟随 Windows 界面语言；中英日韩俄以外用英文。之后以用户选的为准。</summary>
    public static string SystemDefault() => ForSystem(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    public static string ForSystem(string twoLetter)
    {
        var code = twoLetter.ToLowerInvariant();
        return Languages.Any(l => l.Code == code) ? code : "en";
    }

    public void SetLanguage(string? code)
    {
        code = Languages.Any(l => l.Code == code) ? code! : "zh";
        // 日文、韩文、俄文里万一缺一条，显示英文而不是中文
        var table = code == "zh" ? new() : LoadTable(code);
        if (code is not ("zh" or "en"))
            foreach (var (key, text) in LoadTable("en")) table.TryAdd(key, text);
        _table = table;
        Language = code;
        Version++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Version)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChinese)));
        Changed?.Invoke();
    }

    public static Dictionary<string, string> LoadTable(string code)
    {
        var asm = typeof(Loc).Assembly;
        var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith($".Localization.{code}.json", StringComparison.OrdinalIgnoreCase));
        if (name == null) return new();
        using var s = asm.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
    }

    public string Get(string zh)
    {
        if (string.IsNullOrEmpty(zh)) return zh;
        return _table.TryGetValue(zh, out var t) && !string.IsNullOrEmpty(t) ? t : zh;
    }

    /// <summary>翻译一段界面文字。</summary>
    public static string T(string zh) => Instance.Get(zh);

    /// <summary>翻译后按 {0} {1} 填入参数。</summary>
    public static string T(string zh, params object?[] args)
    {
        var f = Instance.Get(zh);
        try { return string.Format(CultureInfo.CurrentCulture, f, args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, zh, args); }
    }
}
