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

/// <summary>枚举 ↔ 单选按钮：值等于 ConverterParameter 时选中；选中时写回这个值。</summary>
public sealed class EnumEquals : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value?.ToString() == parameter?.ToString();

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true && parameter != null ? Enum.Parse(targetType, parameter.ToString()!) : Binding.DoNothing;
}
