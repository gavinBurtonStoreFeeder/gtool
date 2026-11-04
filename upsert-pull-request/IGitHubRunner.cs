using System.Diagnostics;

namespace Gavin.Plugins.UpsertPullRequest;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> RunAsync(IReadOnlyList<string> args);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<GhResult> RunAsync(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return new GhResult(proc.ExitCode, stdout, stderr);
    }
}
