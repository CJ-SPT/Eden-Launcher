using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Eden.Launcher.Converters;

/// <summary>
/// Converts a boolean to a brush so a running account row can take the greenish
/// running color used elsewhere in the UI to indicate the account is active.
/// </summary>
public sealed class BoolToBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is bool running && running ? Brush.Parse("#6ED6AE") : Brushes.Transparent;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
