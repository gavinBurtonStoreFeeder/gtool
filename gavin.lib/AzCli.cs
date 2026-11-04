using System.Diagnostics;

namespace Gavin.Lib;

public static class AzCli
{
    private const string PythonPath = @"C:\Program Files\Microsoft SDKs\Azure\CLI2\python.exe";

    public static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] azArgs)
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
        foreach (var arg in azArgs)
            psi.ArgumentList.Add(arg);
        psi.Environment["AZ_INSTALLER"] = "MSI";

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
    }
}
