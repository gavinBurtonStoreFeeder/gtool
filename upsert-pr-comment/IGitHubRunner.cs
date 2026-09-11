using System.Diagnostics;

namespace Gavin.Plugins.UpsertPrComment;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

/// Takes the whole argument list rather than an api path, because the two calls here are different
/// shapes: creating a comment goes through `gh pr comment`, updating one goes through `gh api`.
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
