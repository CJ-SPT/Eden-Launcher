using System.Globalization;
using Avalonia.Data.Converters;

namespace Eden.Launcher.Converters;

public sealed class SelectedPilotConverter : IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [long pilotId, long preferredPilotId, true] && pilotId == preferredPilotId;
}
