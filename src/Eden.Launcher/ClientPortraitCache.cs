using System.Globalization;
using Eden.Launcher.Core;

namespace Eden.Launcher;

internal static class ClientPortraitCache
{
    private static readonly int[] s_sceneSizes = [128, 256, 512, 64, 32];

    public static string? Resolve(string clientRoot, string? gameAddress, string winePrefix)
    {
        if (string.IsNullOrWhiteSpace(clientRoot) || gameAddress is null)
        {
            return null;
        }

        try
        {
            string host = GameEndpoint.Parse(gameAddress).Host;
            string clientDirectory = Path.Combine(Path.GetFullPath(clientRoot), "tq");
            if (OperatingSystem.IsWindows())
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return CacheDirectory(localAppData, clientDirectory, host);
            }
            if (OperatingSystem.IsLinux() && winePrefix.Length > 0)
            {
                string drive = Path.Combine(winePrefix, "drive_c");
                string relativeDirectory = Path.GetRelativePath(drive, clientDirectory);
                if (
                    relativeDirectory == ".."
                    || relativeDirectory.StartsWith("../", StringComparison.Ordinal)
                    || Path.IsPathRooted(relativeDirectory)
                )
                {
                    return null;
                }
                string localAppData = Path.Combine(drive, "users", Environment.UserName, "AppData", "Local");
                return CacheDirectory(localAppData, @"C:\" + relativeDirectory.Replace('/', '\\'), host);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Settings may contain a partially entered client path.
        }
        return null;
    }

    private static string? CacheDirectory(string localAppData, string clientDirectory, string host)
    {
        if (localAppData.Length == 0)
        {
            return null;
        }
        // Build 3662168 names the cache after the Windows tq path and the /server host.
        string cacheName = string.Concat(
            clientDirectory
                .Replace(":", "", StringComparison.Ordinal)
                .Concat("_" + host)
                .Select(character =>
                    character is '\\' or '/' or ':' || char.IsWhiteSpace(character) ? '_' : char.ToLowerInvariant(character)
                )
        );
        return Path.Combine(localAppData, "CCP", "EVE", cacheName, "cache");
    }

    public static IEnumerable<string> Candidates(string directory, long pilotId)
    {
        string id = pilotId.ToString(CultureInfo.InvariantCulture);
        string submitted = Path.Combine(directory, "Pictures", "Characters");
        yield return Path.Combine(submitted, id + "_256.jpg");
        yield return Path.Combine(submitted, id + "_512.jpg");

        string rendered = Path.Combine(directory, "Storage", "scene_portraits");
        foreach (int size in s_sceneSizes)
        {
            yield return Path.Combine(rendered, FormattableString.Invariant($"{id}_{size}x{size}.jpg"));
        }
    }
}
