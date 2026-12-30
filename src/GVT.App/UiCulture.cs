using System.Windows;
using System.Windows.Markup;
using GVT.Core.Localization;

namespace GVT.App;

/// <summary>
/// 窗口的 xml:lang 跟着界面语言走：主题里的组合字体据此在日语界面改用日文字体
/// （中文字体画日文汉字是中文字形，粗体的部分片假名也变形）。
/// </summary>
internal static class UiCulture
{
    public static void Follow()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Apply((Window)s)));
        Loc.Instance.Changed += () => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            foreach (Window w in Application.Current.Windows) Apply(w);
        });
    }

    /// <summary>某种语言的 xml:lang。对话卡片用它按每句话自己的语种选字形。</summary>
    public static XmlLanguage Of(string language) => XmlLanguage.GetLanguage(language switch
    {
        "ja" => "ja-JP",
        "ko" => "ko-KR",
        "ru" => "ru-RU",
        "en" => "en-US",
        _ => "zh-CN",
    });

    private static void Apply(Window window) => window.Language = Of(Loc.Instance.Language);
}
