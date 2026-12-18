using CommunityToolkit.Mvvm.ComponentModel;
using GVT.App.Services;

namespace GVT.App.ViewModels;

/// <summary>
/// 页面 ViewModel 的基类。界面语言切换时调用 RefreshLanguage：代码里拼出来的文字（T("…")）重新生成一遍；
/// XAML 里的 {l:T …} 会自己刷新，不用管。
/// </summary>
public abstract class PageViewModel(AppServices services) : ObservableObject
{
    protected AppServices S { get; } = services;

    /// <summary>正在从配置填表单（这期间属性变化不当成用户的修改，不保存）。</summary>
    protected bool Loading { get; set; }

    public virtual void RefreshLanguage() { }
}
