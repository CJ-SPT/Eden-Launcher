using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Eden.Launcher;

public sealed class PilotPortrait : Image
{
    public static readonly StyledProperty<string?> CacheDirectoryProperty = AvaloniaProperty.Register<PilotPortrait, string?>(
        nameof(CacheDirectory)
    );
    public static readonly StyledProperty<long> PilotIdProperty = AvaloniaProperty.Register<PilotPortrait, long>(nameof(PilotId));

    private (string Path, long Length, DateTime LastWriteUtc)? _loadedFile;

    public string? CacheDirectory
    {
        get => GetValue(CacheDirectoryProperty);
        set => SetValue(CacheDirectoryProperty, value);
    }

    public long PilotId
    {
        get => GetValue(PilotIdProperty);
        set => SetValue(PilotIdProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == CacheDirectoryProperty || change.Property == PilotIdProperty) && this.IsAttachedToVisualTree())
        {
            Refresh();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Replace(null);
        base.OnDetachedFromVisualTree(e);
    }

    internal void Refresh()
    {
        if (CacheDirectory is { } directory && PilotId > 0)
        {
            foreach (string path in ClientPortraitCache.Candidates(directory, PilotId))
            {
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists)
                    {
                        continue;
                    }
                    var version = (path, file.Length, file.LastWriteTimeUtc);
                    if (version == _loadedFile)
                    {
                        return;
                    }
                    using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    Replace(Bitmap.DecodeToWidth(stream, 128));
                    _loadedFile = version;
                    return;
                }
                catch (Exception error)
                    when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    // The client may be writing this entry. Try another cached size or show the silhouette.
                }
            }
        }
        Replace(null);
    }

    private void Replace(Bitmap? bitmap)
    {
        var previous = Source as Bitmap;
        Source = bitmap;
        _loadedFile = null;
        previous?.Dispose();
    }
}
