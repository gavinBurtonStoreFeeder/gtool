using System.Diagnostics;

namespace Gavin.Plugins.HideComment;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> GraphQlAsync(string requestJson);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<GhResult> GraphQlAsync(string requestJson)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"gavin-hide-comment-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(temp, requestJson);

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
            psi.ArgumentList.Add("graphql");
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
            }
        }
    }
}
