using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using GVT.Core.Localization;

namespace GVT.App.Localization;

/// <summary>
/// XAML 里的界面文字：{l:T 设备与接入}，含逗号等特殊字符时写成 {l:T '文字, 带逗号'}。
/// 绑定到 Loc.Version，切换语言时自动刷新；不解析属性路径，所以任何文字都能当键。
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var b = new Binding(nameof(Loc.Version))
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
            Converter = Converter,
            ConverterParameter = Text,
        };
        return b.ProvideValue(serviceProvider);
    }

    private static readonly LocConverter Converter = new();

    private sealed class LocConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Loc.T(parameter as string ?? "");
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
