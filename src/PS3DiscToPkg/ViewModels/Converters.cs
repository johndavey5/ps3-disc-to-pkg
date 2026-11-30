using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PS3DiscToPkg.ViewModels;

public sealed class StatusBrushConverter : IValueConverter
{
    public static readonly StatusBrushConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string) switch
    {
        "ready" => new SolidColorBrush(Color.Parse("#4F7BFF")),
        "working" => new SolidColorBrush(Color.Parse("#FFB020")),
        "done" => new SolidColorBrush(Color.Parse("#2FD47A")),
        "key" => new SolidColorBrush(Color.Parse("#FF8A3D")),
        "error" => new SolidColorBrush(Color.Parse("#FF5470")),
        _ => new SolidColorBrush(Color.Parse("#8A93B5")),
    };
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ChevronConverter : IValueConverter
{
    public static readonly ChevronConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? "▴" : "▾";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
