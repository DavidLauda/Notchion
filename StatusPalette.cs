using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Notchion;

public sealed class StatusPalette : IValueConverter
{
    private static readonly Dictionary<string, (Brush Text, Brush Fill, Brush Hover)> Colors =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["default"] = Tone("#BCB9B0", "#2A2A28", "#363632"),
            ["gray"] = Tone("#C2BFB6", "#2D2D2B", "#3A3A36"),
            ["brown"] = Tone("#DAB79B", "#382D26", "#48392F"),
            ["orange"] = Tone("#F2BB91", "#3C2D23", "#4E392B"),
            ["yellow"] = Tone("#E8CE89", "#373122", "#49402A"),
            ["green"] = Tone("#93CEA9", "#24362C", "#2B4536"),
            ["blue"] = Tone("#9BC9F5", "#232E3B", "#2B4055"),
            ["purple"] = Tone("#D1B5E9", "#332B3C", "#42344F"),
            ["pink"] = Tone("#E9B1CC", "#392B34", "#4A3542"),
            ["red"] = Tone("#F0B0AA", "#3A2B2A", "#4D3532")
        };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var colors = Colors.GetValueOrDefault(value as string ?? "", Colors["default"]);
        return parameter switch
        {
            "Fill" => colors.Fill,
            "Hover" => colors.Hover,
            _ => colors.Text
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static (Brush, Brush, Brush) Tone(string text, string fill, string hover) =>
        (FrozenBrush(text), FrozenBrush(fill), FrozenBrush(hover));

    private static Brush FrozenBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
