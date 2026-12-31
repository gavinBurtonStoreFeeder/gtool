using System.ComponentModel;

namespace Gavin.Plugins.DockerBuild;

public abstract record DaemonProbe
{
    private DaemonProbe()
    {
    }

    public sealed record Reachable(string ServerVersion) : DaemonProbe;

    public sealed record Unreachable(string Reason) : DaemonProbe;
}

public interface IDockerDaemonProbe
{
    Task<DaemonProbe> ProbeAsync(string dockerExecutable);
}

public sealed class DockerInfoProbe : IDockerDaemonProbe
{
    public static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(30);

    public async Task<DaemonProbe> ProbeAsync(string dockerExecutable)
    {
        var lines = new List<string>();
        using var timeout = new CancellationTokenSource(AnswerTimeout);

        try
        {
            var exitCode = await ProcessLines.RunAsync(
                dockerExecutable,
                ["info", "--format", "{{.ServerVersion}}"],
                new Dictionary<string, string>(),
                lines.Add,
                timeout.Token);

            var answer = lines.FirstOrDefault(line => line.Trim().Length > 0)?.Trim() ?? "";

            return exitCode == 0 && answer.Length > 0
                ? new DaemonProbe.Reachable(answer)
                : new DaemonProbe.Unreachable(answer.Length > 0 ? answer : $"docker info exited with code {exitCode} and printed nothing");
        }
        catch (OperationCanceledException)
        {
            return new DaemonProbe.Unreachable($"docker info did not answer within {AnswerTimeout.TotalSeconds:0} seconds");
        }
        catch (Win32Exception exception)
        {
            return new DaemonProbe.Unreachable($"{dockerExecutable} could not be started: {exception.Message}");
        }
    }
}
