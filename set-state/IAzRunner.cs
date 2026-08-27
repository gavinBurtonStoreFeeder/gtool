using System.Diagnostics;

namespace Gavin.Plugins.SetState;

public sealed record AzResult(int ExitCode, string Stdout, string Stderr);

public interface IAzRunner
{
    Task<AzResult> RunAsync(params string[] args);
}

/// az is a .cmd wrapping python, and cmd.exe truncates multi-line arguments, so python is invoked directly.
public sealed class AzCliRunner : IAzRunner
{
    private const string PythonPath = @"C:\Program Files\Microsoft SDKs\Azure\CLI2\python.exe";

    public async Task<AzResult> RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo(PythonPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-IBm");
        psi.ArgumentList.Add("azure.cli");
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.Environment["AZ_INSTALLER"] = "MSI";

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return new AzResult(proc.ExitCode, stdout, stderr);
    }
}
