using System.ComponentModel;
using System.Diagnostics;

namespace Gavin.Plugins.RunHurl;

public sealed record ProcessRun(bool Started, int ExitCode, string Output)
{
    public const int NotStartedExitCode = 127;

    public static ProcessRun NotStarted(string fileName, string cause) =>
        new(false, NotStartedExitCode, $"could not start {fileName}: {cause}");
}

public interface IProcessRunner
{
    Task<ProcessRun> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessRun> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Win32Exception ex)
        {
            return ProcessRun.NotStarted(fileName, ex.Message);
        }

        if (process is null)
            return ProcessRun.NotStarted(fileName, "Process.Start returned no process");

        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new ProcessRun(true, process.ExitCode, await stdout + await stderr);
        }
    }
}
