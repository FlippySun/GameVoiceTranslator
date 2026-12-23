using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GVT.App.ViewModels;

namespace GVT.App.Views;

/// <summary>设备与接入页。密码框、把某一块滚到眼前这些纯界面的事在这里。</summary>
public partial class SetupPage : UserControl
{
    public SetupPage() => InitializeComponent();

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SetupViewModel vm && vm.SaveKey(ApiKeyBox.Password)) ApiKeyBox.Clear();
    }

    /// <summary>光标放到 API Key 输入框上。</summary>
    public void FocusApiKey() => Dispatcher.BeginInvoke(() => { ApiKeyBox.Focus(); ApiKeyBox.BringIntoView(); }, DispatcherPriority.Loaded);

    /// <summary>滚到音频设备并闪两下。</summary>
    public void ShowDevices() => Dispatcher.BeginInvoke(() =>
    {
        DeviceCard.BringIntoView();
        DeviceCard.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames = { new LinearDoubleKeyFrame(0.55, KeyTime.FromPercent(0.25)), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.5)), new LinearDoubleKeyFrame(0.55, KeyTime.FromPercent(0.75)), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)) },
            Duration = TimeSpan.FromMilliseconds(900),
        });
    }, DispatcherPriority.Loaded);

    /// <summary>滚到“在游戏 / 语音软件里这样设置”。</summary>
    public void ShowGuide() => Dispatcher.BeginInvoke(() => GuideCard.BringIntoView(), DispatcherPriority.Loaded);

    /// <summary>“翻译方式”卡片（截图检查用）。</summary>
    public FrameworkElement TranslationCard => TransCard;
}
