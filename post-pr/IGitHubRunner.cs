using System.Diagnostics;

namespace Gavin.Plugins.PostPr;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> PostJsonAsync(string apiPath, string json);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    // Temp file, not an argument: a summary plus inline comments exceeds the command line limit.
    public async Task<GhResult> PostJsonAsync(string apiPath, string json)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"gavin-review-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(temp, json);

        try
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
            psi.ArgumentList.Add("--method");
            psi.ArgumentList.Add("POST");
            psi.ArgumentList.Add("--input");
            psi.ArgumentList.Add(temp);

            using var proc = Process.Start(psi)!;
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return new GhResult(proc.ExitCode, stdout, stderr);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
                // a leftover temp file is not worth failing a posted review over
            }
        }
    }
}
