using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace Eden.Launcher.Core;

public sealed record LogLiteOptions(string? ExecutablePath);

internal static class LogLite
{
    // Build 3662168 initializes Blue's socket logger at startup. Blue and CCP's LogLite 1.5.0 both use port 0xCC9.
    private const int Port = 3273;
    private static readonly TimeSpan s_startupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromMilliseconds(100);

    internal static async Task EnsureListeningAsync(string root, LogLiteOptions options, long accountId, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (IsListening())
        {
            return;
        }

        string? path = options.ExecutablePath;
        if (string.IsNullOrWhiteSpace(path) && OperatingSystem.IsWindows())
        {
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve-online", "LogLite.exe");
        }
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            throw new IOException(
                "LogLite.exe could not be found. Choose its executable in Settings or clear Run LogLite with game client."
            );
        }

        using var process = Start(root, path, accountId);
        long startedAt = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(startedAt) < s_startupTimeout)
        {
            cancellation.ThrowIfCancellationRequested();
            if (IsListening())
            {
                return;
            }
            if (process.HasExited)
            {
                throw new IOException("LogLite exited before it could listen for client logs.");
            }
            await Task.Delay(s_pollInterval, cancellation);
        }
        throw new IOException("LogLite did not start listening on port 3273. Check the LogLite window and try again.");
    }

    private static bool IsListening()
    {
        try
        {
            return IPGlobalProperties
                .GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint =>
                    endpoint.Port == Port
                    && (
                        endpoint.Address.Equals(IPAddress.Loopback)
                        || endpoint.Address.Equals(IPAddress.Any)
                        || endpoint.Address.Equals(IPAddress.IPv6Any)
                    )
                );
        }
        catch (NetworkInformationException error)
        {
            throw new IOException("Could not check whether LogLite is listening.", error);
        }
    }

    private static Process Start(string root, string path, long accountId)
    {
        try
        {
            return Process.Start(ClientProcesses.CreateExecutableStartInfo(root, path, accountId))
                ?? throw new IOException("LogLite could not start.");
        }
        catch (Win32Exception error)
        {
            throw new IOException("LogLite could not start. Check the executable selected in Settings.", error);
        }
    }
}
