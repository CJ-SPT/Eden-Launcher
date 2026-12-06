using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Eden.Launcher.Core;

namespace Eden.Launcher.Converters;

/// <summary>
/// Converts a pilot ID into a background brush: highlighted when the pilot matches
/// the account's <see cref="SavedAccount.DefaultPilotId"/>, transparent otherwise.
/// The <see cref="IValueConverter.ConvertBack"/> is not supported.
/// </summary>
public sealed class DefaultPilotBackgroundConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is long pilotId && parameter is long defaultPilotId && pilotId == defaultPilotId)
        {
            return new SolidColorBrush(Color.Parse("#59C7CF"));
        }
        return new SolidColorBrush(Color.Parse("Transparent"));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
