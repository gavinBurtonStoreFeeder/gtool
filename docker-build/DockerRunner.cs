namespace Gavin.Plugins.DockerBuild;

public interface IDockerRunner
{
    Task<int> RunAsync(string dockerExecutable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine);
}

public sealed class ProcessDockerRunner : IDockerRunner
{
    public Task<int> RunAsync(string dockerExecutable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine) =>
        ProcessLines.RunAsync(dockerExecutable, arguments, environment, onLine, CancellationToken.None);
}
