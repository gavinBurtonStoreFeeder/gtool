using System.Diagnostics;

namespace Gavin.Plugins.RequestReview;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> GetAsync(string apiPath);
    Task<GhResult> GetAllPagesAsync(string apiPath);
    Task<GhResult> SendJsonAsync(string apiPath, string method, string json);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public Task<GhResult> GetAsync(string apiPath) => RunAsync(apiPath, null, null, false);

    public Task<GhResult> GetAllPagesAsync(string apiPath) => RunAsync(apiPath, null, null, true);

    public async Task<GhResult> SendJsonAsync(string apiPath, string method, string json)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"gavin-request-review-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(temp, json);

        try
        {
            return await RunAsync(apiPath, method, temp, false);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<GhResult> RunAsync(string apiPath, string? method, string? inputFile, bool allPages)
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

        if (allPages)
        {
            psi.ArgumentList.Add("--paginate");
            psi.ArgumentList.Add("--slurp");
        }

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return new GhResult(proc.ExitCode, stdout, stderr);
    }
}
