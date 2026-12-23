using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using GVT.Core.Soundboard;

using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>语音轮盘：按住快捷键时出现在鼠标位置，滑向某一段、松手就发。只负责显示，什么时候开关和播放由主窗口决定。</summary>
public partial class WheelWindow : Window
{
    private const double Center = 220, SlotRadius = 148, Inner = 75, Outer = 218;

    private readonly List<Border> _slots = new();
    private IReadOnlyList<SoundClip> _clips = Array.Empty<SoundClip>();
    private WheelSelector _selector = new(0);
    private string? _playingId;
    private int? _shown;
    private IntPtr _hwnd;

    public WheelWindow()
    {
        InitializeComponent();
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        // 鼠标穿透、不抢焦点、不出现在 Alt+Tab 里（和字幕浮窗一样）
        var ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public bool IsOpen { get; private set; }

    public void Open(IReadOnlyList<SoundClip> clips, string? playingId)
    {
        _clips = clips;
        _playingId = playingId;
        _selector = new WheelSelector(clips.Count);
        BuildSlots();
        _shown = -1;
        Refresh();
        Opacity = 0; // 先挪到鼠标位置再显示，避免在上次的位置闪一下
        Show();
        MoveToCursor();
        Opacity = 1;
        IsOpen = true;
    }

    public void MoveMouse(int dx, int dy)
    {
        if (!IsOpen) return;
        _selector.Move(dx, dy);
        Refresh();
    }

    /// <summary>收起轮盘，返回选中的那段（停在中间返回 null）。</summary>
    public SoundClip? Dismiss()
    {
        var picked = _selector.Selected is { } i ? _clips[i] : null;
        IsOpen = false;
        Hide();
        return picked;
    }

    private void BuildSlots()
    {
        Slots.Children.Clear();
        _slots.Clear();
        for (int i = 0; i < _clips.Count; i++)
        {
            var clip = _clips[i];
            var text = new TextBlock
            {
                Text = (clip.Id == _playingId ? "♪ " : "") + clip.Name,
                FontSize = 12.5,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 36,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var slot = new Border { Width = 108, Height = 48, CornerRadius = new CornerRadius(10), Padding = new Thickness(7, 4, 7, 4), Child = text };
            var angle = i * 2 * Math.PI / _clips.Count;
            Canvas.SetLeft(slot, Center + Math.Sin(angle) * SlotRadius - slot.Width / 2);
            Canvas.SetTop(slot, Center - Math.Cos(angle) * SlotRadius - slot.Height / 2);
            _slots.Add(slot);
            Slots.Children.Add(slot);
        }
    }

    private void Refresh()
    {
        var selected = _selector.Selected;
        if (selected == _shown) return;
        _shown = selected;
        for (int i = 0; i < _slots.Count; i++)
        {
            bool on = i == selected;
            _slots[i].Background = on ? (Brush)FindResource("B.MeGradient") : new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
            ((TextBlock)_slots[i].Child).Foreground = on ? new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x10)) : Brushes.White;
            ((TextBlock)_slots[i].Child).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Sector.Data = selected is { } s ? SectorOf(s, _clips.Count) : null;
        if (selected is { } n)
        {
            CenterTitle.Text = _clips[n].Name;
            CenterHint.Text = T("松手发给队友");
        }
        else if (_playingId != null)
        {
            CenterTitle.Text = T("停止播放");
            CenterHint.Text = T("滑向另一段换着放");
        }
        else
        {
            CenterTitle.Text = T("取消");
            CenterHint.Text = T("滑动鼠标选一段");
        }
    }

    /// <summary>选中那一格的扇形底色。</summary>
    private static Geometry SectorOf(int index, int count)
    {
        if (count == 1) return new EllipseGeometry(new Point(Center, Center), Outer, Outer);
        double step = 2 * Math.PI / count, from = index * step - step / 2, to = from + step;
        Point At(double a, double r) => new(Center + Math.Sin(a) * r, Center - Math.Cos(a) * r);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(At(from, Inner), true, true);
            c.LineTo(At(from, Outer), true, false);
            c.ArcTo(At(to, Outer), new Size(Outer, Outer), 0, step > Math.PI, SweepDirection.Clockwise, true, false);
            c.LineTo(At(to, Inner), true, false);
            c.ArcTo(At(from, Inner), new Size(Inner, Inner), 0, step > Math.PI, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>中心对准鼠标（游戏里鼠标锁在画面中间），不超出那块屏幕。按物理像素算，多屏缩放比例不同也对得准。</summary>
    private void MoveToCursor()
    {
        if (!GetCursorPos(out var p)) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromPoint(p, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)) return;
        for (int i = 0; i < 2; i++) // 挪到缩放比例不同的屏幕后窗口大小会变，再量一次
        {
            if (!GetWindowRect(_hwnd, out var r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            int x = Math.Clamp(p.X - w / 2, info.Monitor.Left, Math.Max(info.Monitor.Left, info.Monitor.Right - w));
            int y = Math.Clamp(p.Y - h / 2, info.Monitor.Top, Math.Max(info.Monitor.Top, info.Monitor.Bottom - h));
            SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, x, y, 0, 0, 0x0001 | 0x0010 /* NOSIZE | NOACTIVATE */);
        }
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint p, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
}
