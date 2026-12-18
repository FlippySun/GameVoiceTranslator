using System.Windows;
using System.Windows.Threading;
using GVT.Core.Config;

namespace GVT.App.Services;

/// <summary>页面 ViewModel 需要主窗口做的事：提示、对话框归属、选文件、跳到别的页面。</summary>
public interface IShell
{
    /// <summary>底部弹出一条提示，几秒后消失。</summary>
    void Toast(string text);
    /// <summary>对话框的所属窗口。</summary>
    Window Owner { get; }
    /// <summary>翻译是否正在运行。</summary>
    bool EngineRunning { get; }
    /// <summary>跳到某个页面（home / setup / voice / terms / soundboard / overlay / settings / diag）。</summary>
    void Navigate(string page);
}

/// <summary>
/// 各页面共用的东西：配置、术语、主窗口。配置的保存统一从这里走：连续改动（拖滑块）合并成一次写盘。
/// </summary>
public sealed class AppServices
{
    private readonly DispatcherTimer? _saveTimer;

    public AppServices(AppConfig config, TermStore terms, IShell shell, bool debounceSave = true)
    {
        Config = config;
        Terms = terms;
        Shell = shell;
        if (debounceSave && Application.Current?.Dispatcher is { } d)
        {
            _saveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => FlushSave(), d) { IsEnabled = false };
        }
    }

    public AppConfig Config { get; }
    public TermStore Terms { get; }
    public IShell Shell { get; }

    /// <summary>配置改了：稍后保存（400 毫秒内的多次改动只写一次）。</summary>
    public void SaveConfig()
    {
        if (_saveTimer == null) { Config.Save(); return; }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>马上把还没保存的配置写盘（退出前调用）。</summary>
    public void FlushSave()
    {
        if (_saveTimer is { IsEnabled: true }) _saveTimer.Stop();
        Config.Save();
    }
}
