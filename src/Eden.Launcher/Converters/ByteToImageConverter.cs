using System.Globalization;
using System.IO;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Eden.Launcher.Converters;

/// <summary>
/// Converts a byte array containing an image into an Avalonia <see cref="Bitmap"/>
/// for use as an <see cref="Avalonia.Controls.Image"/> source. Returns null for
/// empty or null input so the image simply does not render.
/// </summary>
public sealed class ByteToImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] bytes || bytes.Length == 0)
        {
            return null;
        }
        try
        {
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
