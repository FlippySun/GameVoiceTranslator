using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace GVT.App.Controls;

/// <summary>bool → Visibility。Invert = true 时反过来（true 隐藏、false 显示）。</summary>
public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is true || value is int i && i != 0 || value is string s && s.Length > 0;
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is Visibility.Visible) ^ Invert;
}
