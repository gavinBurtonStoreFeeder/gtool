using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild;

public sealed record BuildRequest(
    string ContextPath,
    string DockerfilePath,
    string Tag,
    bool Pull,
    bool NoCache,
    string? OutFile,
    string GrantKey);

public sealed record PathProbe(string WorkingDirectory, Func<string, bool> DirectoryExists, Func<string, bool> FileExists)
{
    public static PathProbe Current() => new(Environment.CurrentDirectory, Directory.Exists, File.Exists);
}

public abstract record DockerBuildArguments
{
    private static readonly HashSet<string> CredentialArgumentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        StoreFeederFeed.UserNameBuildArg, StoreFeederFeed.TokenBuildArg, "pat", "token", "password", "username", "user",
    };

    private DockerBuildArguments()
    {
    }

    public sealed record Build(BuildRequest Request) : DockerBuildArguments;

    public sealed record EditCredentials : DockerBuildArguments;

    public sealed record ShowHelp : DockerBuildArguments;

    public sealed record Rejected(IReadOnlyList<FieldProblem> Problems) : DockerBuildArguments;

    public static DockerBuildArguments Parse(IReadOnlyList<string> args, PathProbe paths)
    {
        if (args.Count == 0 || (args.Count == 1 && args[0] is "help" or "--help" or "-h" or "/?"))
            return new ShowHelp();

        if (args.Count == 1 && args[0] == "credentials")
            return new EditCredentials();

        var problems = new List<FieldProblem>();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pull = false;
        var noCache = false;

        void Take(string name, string value, int position)
        {
            if (!values.TryAdd(name, value))
                problems.Add(new FieldProblem(name, $"{name} is given more than once (argument {position})."));
        }

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var position = i + 1;

            if (arg == "--pull")
                pull = true;
            else if (arg == "--no-cache")
                noCache = true;
            else if (arg is "--out" or "--grant")
            {
                var name = arg[2..];

                if (i + 1 < args.Count)
                    Take(name, args[++i], position);
                else
                    problems.Add(new FieldProblem(name, $"{arg} needs a value after it."));
            }
            else if (arg.StartsWith("--out=", StringComparison.Ordinal) || arg.StartsWith("--grant=", StringComparison.Ordinal))
            {
                var split = arg.IndexOf('=');
                Take(arg[2..split], arg[(split + 1)..], position);
            }
            else if (arg.IndexOf('=') is var split and > 0)
            {
                var name = arg[..split];

                if (CredentialArgumentNames.Contains(name))
                    problems.Add(new FieldProblem(name, "The feed credential is never taken from an argument. Add it in the window opened by 'gavin docker-build credentials'."));
                else if (name is "path" or "tag" or "dockerfile" or "grant")
                    Take(name, arg[(split + 1)..], position);
                else
                    problems.Add(new FieldProblem(name, $"'{name}=' is not an argument of docker-build (argument {position})."));
            }
            else if (arg == "credentials")
                problems.Add(new FieldProblem("credentials", "'credentials' takes no other arguments."));
            else
                problems.Add(new FieldProblem($"args[{position}]", $"Argument {position} is not recognised. Arguments are name=value pairs or the flags listed in help."));
        }

        var contextPath = ResolveContextFolder(values, paths, problems);

        string? dockerfilePath = null;

        if (contextPath is not null || values.ContainsKey("dockerfile"))
        {
            var given = values.TryGetValue("dockerfile", out var dockerfile) ? dockerfile.Trim() : "Dockerfile";

            if (given.Length == 0)
                problems.Add(new FieldProblem("dockerfile", "dockerfile= is empty. Leave it out to use Dockerfile in the build context."));
            else if (given.StartsWith('-'))
                problems.Add(new FieldProblem("dockerfile", "dockerfile= cannot start with '-'."));
            else
            {
                var full = Path.GetFullPath(given, contextPath ?? paths.WorkingDirectory);

                if (paths.FileExists(full))
                    dockerfilePath = full;
                else
                    problems.Add(new FieldProblem("dockerfile", $"No Dockerfile at {full}."));
            }
        }

        var tag = values.TryGetValue("tag", out var tagValue) ? tagValue.Trim() : "";

        if (tag.Length == 0)
            problems.Add(new FieldProblem("tag", "tag= is required, for example tag=sfclassic-service:local."));
        else if (tag.StartsWith('-') || tag.Any(char.IsWhiteSpace))
            problems.Add(new FieldProblem("tag", "tag= cannot start with '-' or contain whitespace."));

        string? outFile = null;

        if (values.TryGetValue("out", out var outValue))
        {
            if (outValue.Trim().Length == 0)
                problems.Add(new FieldProblem("out", "--out needs a file path."));
            else
            {
                outFile = Path.GetFullPath(outValue.Trim(), paths.WorkingDirectory);
                var folder = Path.GetDirectoryName(outFile);

                if (folder is not null && !paths.DirectoryExists(folder))
                    problems.Add(new FieldProblem("out", $"The folder for --out does not exist: {folder}."));
                else if (paths.DirectoryExists(outFile))
                    problems.Add(new FieldProblem("out", $"--out names a folder, not a file: {outFile}."));
            }
        }

        if (problems.Count > 0)
            return new Rejected(problems);

        return new Build(new BuildRequest(
            contextPath!,
            dockerfilePath!,
            tag,
            pull,
            noCache,
            outFile,
            values.TryGetValue("grant", out var grant) ? grant.Trim() : ""));
    }

    private static string? ResolveContextFolder(Dictionary<string, string> values, PathProbe paths, List<FieldProblem> problems)
    {
        if (!values.TryGetValue("path", out var given) || given.Trim().Length == 0)
        {
            problems.Add(new FieldProblem("path", "path= is required: the folder to use as the docker build context."));
            return null;
        }

        var full = Path.GetFullPath(given.Trim(), paths.WorkingDirectory);

        if (!paths.DirectoryExists(full))
        {
            problems.Add(new FieldProblem("path", $"No folder at {full}."));
            return null;
        }

        return full;
    }
}
