using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>按键在界面上的叫法。</summary>
public static class KeyNames
{
    public static string Of(string key) => key switch
    {
        "XButton1" => T("鼠标后侧键"),
        "XButton2" => T("鼠标前侧键"),
        "MiddleButton" => T("鼠标中键"),
        "" => T("未设置"),
        _ => key,
    };
}
