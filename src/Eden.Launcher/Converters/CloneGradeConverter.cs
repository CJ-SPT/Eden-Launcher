using System.Globalization;
using Avalonia.Data.Converters;
using Eden.Launcher.Core;

namespace Eden.Launcher.Converters;

/// <summary>
/// Converts a pilot's clone grade ("Alpha"/"Omega") into a short badge string
/// ("α"/"Ω") for display next to the pilot name on the account card.
/// </summary>
public sealed class CloneGradeConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            "Omega" => "Ω",
            "Alpha" => "α",
            _ => "",
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
