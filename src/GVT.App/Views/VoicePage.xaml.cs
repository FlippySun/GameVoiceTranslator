using System.Windows.Controls;

namespace GVT.App.Views;

/// <summary>声音页（逻辑在 ViewModels/VoiceViewModel、CloneViewModel）。</summary>
public partial class VoicePage : UserControl
{
    public VoicePage() => InitializeComponent();

    /// <summary>滚到最底（截图用）。</summary>
    public void ScrollToEnd() => Scroll.ScrollToEnd();

    /// <summary>让“个人音色”卡片露出来（截图用）。</summary>
    public void ScrollToClone() => CloneCard.BringIntoView();
}
