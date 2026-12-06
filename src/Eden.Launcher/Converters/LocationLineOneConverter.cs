using System.Globalization;
using Avalonia.Data.Converters;
using Eden.Launcher.Core;

namespace Eden.Launcher.Converters;

/// <summary>
/// Formats a pilot's location as "Region - Constellation - System" for the first
/// line of the location display on the account card. Missing fields are skipped.
/// </summary>
public sealed class LocationLineOneConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not PilotLocation loc)
        {
            return "";
        }

        var parts = new List<string?>();
        if (loc.Region is { } region && region.Length > 0)
        {
            parts.Add(region);
        }
        if (loc.Constellation is { } constellation && constellation.Length > 0)
        {
            parts.Add(constellation);
        }
        if (loc.System is { } system && system.Length > 0)
        {
            parts.Add(system);
        }

        return parts.Count > 0 ? string.Join(" - ", parts) : "";
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
