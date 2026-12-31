namespace Gavin.Plugins.DockerBuild;

public abstract record DockerLocation
{
    private DockerLocation()
    {
    }

    public sealed record Found(string ExecutablePath) : DockerLocation;

    public sealed record NotInstalled(IReadOnlyList<string> Searched) : DockerLocation;
}

public interface IDockerLocator
{
    DockerLocation Locate();
}

public sealed class DockerLocator(string? pathVariable, string localAppData, string programFiles, Func<string, bool> fileExists) : IDockerLocator
{
    public const string ExecutableName = "docker.exe";
    public const string DockerDesktopUserFolder = @"Programs\DockerDesktop";

    public static DockerLocator ForCurrentUser() => new(
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        File.Exists);

    public DockerLocation Locate()
    {
        var searched = new List<string>();

        foreach (var folder in (pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(folder.Trim('"'), ExecutableName);
            searched.Add(candidate);

            if (fileExists(candidate))
                return new DockerLocation.Found(candidate);
        }

        foreach (var root in new[] { Path.Combine(localAppData, DockerDesktopUserFolder), Path.Combine(programFiles, "Docker", "Docker") })
        {
            var candidate = Path.Combine(root, "resources", "bin", ExecutableName);
            searched.Add(candidate);

            if (fileExists(candidate))
                return new DockerLocation.Found(candidate);
        }

        return new DockerLocation.NotInstalled(searched);
    }
}
