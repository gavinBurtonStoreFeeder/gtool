using System.Diagnostics;

namespace Gavin.Plugins.UpsertSlackReply;

public sealed record GetTokenResult(int ExitCode, string Stdout, string Stderr)
{
    public bool Succeeded => ExitCode == 0;
}

public interface IGetTokenRunner
{
    Task<GetTokenResult> CallAsync(string grant, string method, IReadOnlyList<KeyValuePair<string, string>> parameters);

    Task<GetTokenResult> WriteAsync(string agentName, string reason, string method, string formJson);
}

public sealed class GetTokenCliRunner : IGetTokenRunner
{
    public const string GetTokenExe = "get-token";

    public const string Service = "slack";

    public Task<GetTokenResult> CallAsync(string grant, string method, IReadOnlyList<KeyValuePair<string, string>> parameters) =>
        RunAsync(["call", grant, method, .. parameters.Select(pair => pair.Key + "=" + pair.Value)]);

    public async Task<GetTokenResult> WriteAsync(string agentName, string reason, string method, string formJson)
    {
        var formFile = Path.Combine(Path.GetTempPath(), $"gavin-slack-form-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(formFile, formJson);

        try
        {
            return await RunAsync(["write", Service, agentName, reason, method, "--form", formFile]);
        }
        finally
        {
            try
            {
                File.Delete(formFile);
            }
            catch (IOException error)
            {
                Console.Error.WriteLine($"Warning: could not delete the form file {formFile}: {error.Message}");
            }
        }
    }

    private static async Task<GetTokenResult> RunAsync(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(GetTokenExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process? started;

        try
        {
            started = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new InvalidOperationException($"Could not start {GetTokenExe}, which must be on PATH: {error.Message}", error);
        }

        using var process = started ?? throw new InvalidOperationException($"{GetTokenExe} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return new GetTokenResult(process.ExitCode, await stdout, await stderr);
    }
}
