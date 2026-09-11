using System.Diagnostics;

namespace Gavin.Plugins.UpsertGitHubReply;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> GetAsync(string apiPath);
    Task<GhResult> SendJsonAsync(string apiPath, string method, string json);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public Task<GhResult> GetAsync(string apiPath) => RunAsync(apiPath, null, null);

    // The body goes through a temp file rather than an argument, so a long reply cannot hit the
    // Windows command line length limit and nothing has to be escaped for a shell.
    public async Task<GhResult> SendJsonAsync(string apiPath, string method, string json)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"gavin-reply-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(temp, json);

        try
        {
            return await RunAsync(apiPath, method, temp);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
                // a leftover temp file is not worth failing a posted reply over
            }
        }
    }

    private static async Task<GhResult> RunAsync(string apiPath, string? method, string? inputFile)
    {
        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("api");
        psi.ArgumentList.Add(apiPath);

        if (method is not null)
        {
            psi.ArgumentList.Add("--method");
            psi.ArgumentList.Add(method);
        }

        if (inputFile is not null)
        {
            psi.ArgumentList.Add("--input");
            psi.ArgumentList.Add(inputFile);
        }

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return new GhResult(proc.ExitCode, stdout, stderr);
    }
}
