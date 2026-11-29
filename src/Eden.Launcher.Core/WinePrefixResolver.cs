namespace Eden.Launcher.Core;

public sealed class WinePrefixResolver(string root)
{
    public string? Resolve()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        string path = Path.GetFullPath(root);
        while (true)
        {
            if (IsWinePrefixRoot(path))
            {
                return path;
            }

            string? parent = Path.GetDirectoryName(path);
            if (parent is null || parent == path)
            {
                return null;
            }

            path = parent;
        }
    }

    private static bool IsWinePrefixRoot(string path) =>
        Directory.Exists(Path.Combine(path, "drive_c"))
        && File.Exists(Path.Combine(path, "system.reg"))
        && File.Exists(Path.Combine(path, "user.reg"));
}
