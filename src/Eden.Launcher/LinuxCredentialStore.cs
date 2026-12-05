using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Eden.Launcher.Core;

namespace Eden.Launcher;

public sealed class LinuxCredentialStore : ICredentialStore
{
    public string? Read(string serverAddress, string userName)
    {
        ProcessResult result = Run("lookup", serverAddress, userName);
        if (result.ExitCode == 1 && string.IsNullOrEmpty(result.Error))
        {
            return null;
        }
        EnsureSuccess(result);
        return result.Output.TrimEnd('\r', '\n');
    }

    public void Write(string serverAddress, string userName, string? refreshToken)
    {
        ProcessResult result = Run(refreshToken is null ? "clear" : "store", serverAddress, userName, refreshToken);
        if (refreshToken is null && result.ExitCode == 1 && string.IsNullOrEmpty(result.Error))
        {
            // Clearing a remembered sign-in that was never stored is a no-op success.
            return;
        }
        EnsureSuccess(result);
    }

    private static ProcessResult Run(string operation, string serverAddress, string userName, string? refreshToken = null)
    {
        var start = new ProcessStartInfo("secret-tool")
        {
            UseShellExecute = false,
            RedirectStandardInput = refreshToken is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(operation);
        if (operation == "store")
        {
            start.ArgumentList.Add("--label=Eden Launcher");
        }
        start.ArgumentList.Add("application");
        start.ArgumentList.Add("eden-launcher");
        start.ArgumentList.Add("server");
        start.ArgumentList.Add(CanonicalAddress(serverAddress));
        start.ArgumentList.Add("username");
        start.ArgumentList.Add(userName.Trim().ToUpperInvariant());

        using Process process =
            Process.Start(start) ?? throw new IOException("The Linux Secret Service credential helper could not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (refreshToken is not null)
        {
            process.StandardInput.WriteLine(refreshToken);
            process.StandardInput.Close();
        }
        process.WaitForExit();
        string outputText = output.GetAwaiter().GetResult();
        string errorText = error.GetAwaiter().GetResult();
        return new(process.ExitCode, outputText, errorText);
    }

    private static string CanonicalAddress(string address)
    {
        string identity = new Uri(address).AbsoluteUri.TrimEnd('/');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static void EnsureSuccess(ProcessResult result)
    {
        if (result.ExitCode != 0)
        {
            throw new IOException("The Linux Secret Service could not access the remembered sign-in.");
        }
    }

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
