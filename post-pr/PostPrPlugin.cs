using System.Diagnostics;
using Gavin.Sdk;

namespace Gavin.Plugins.PostPr;

public sealed class PostPrPlugin : IGavinPlugin
{
    public string Command => "post-code-review";
    public string Description => "Post a code review to a GitHub pull request (approve, request-changes, or comment)";

    public string HelpText => """
        Usage:
          gavin post-code-review repo=<repo-name> pr=<number> path=<body-file> state=<approve|request-changes|comment>

        All four arguments are required and can be in any order.

        repo   Short repo name (e.g. sfclassic-service). Resolved as StoreFeeder/<repo>.
        pr     PR number.
        path   Path to a text file containing the review body.
        state  One of: approve, request-changes, comment.
        """;

    private const string Org = "StoreFeeder";
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<int> RunAsync(string[] args)
    {
        string? repo = null, pr = null, path = null, state = null;

        foreach (var arg in args)
        {
            if (arg.StartsWith("repo=", StringComparison.OrdinalIgnoreCase))
                repo = arg[5..];
            else if (arg.StartsWith("pr=", StringComparison.OrdinalIgnoreCase))
                pr = arg[3..];
            else if (arg.StartsWith("path=", StringComparison.OrdinalIgnoreCase))
                path = arg[5..];
            else if (arg.StartsWith("state=", StringComparison.OrdinalIgnoreCase))
                state = arg[6..].ToLowerInvariant();
        }

        if (repo is null || pr is null || path is null || state is null)
            return Error("Missing required argument. Need: repo=<name> pr=<number> path=<file> state=<approve|request-changes|comment>");

        if (!int.TryParse(pr, out _))
            return Error($"pr must be a number, got '{pr}'");

        if (!File.Exists(path))
            return Error($"Body file not found: {path}");

        var stateFlag = state switch
        {
            "approve" => "--approve",
            "request-changes" => "--request-changes",
            "comment" => "--comment",
            _ => null,
        };

        if (stateFlag is null)
            return Error($"Invalid state '{state}'. Must be: approve, request-changes, comment");

        var fullRepo = $"{Org}/{repo}";
        var body = await File.ReadAllTextAsync(path);

        Console.WriteLine($"Posting {state} review to {fullRepo}#{pr}");

        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("pr");
        psi.ArgumentList.Add("review");
        psi.ArgumentList.Add(pr);
        psi.ArgumentList.Add("--repo");
        psi.ArgumentList.Add(fullRepo);
        psi.ArgumentList.Add("--body");
        psi.ArgumentList.Add(body);
        psi.ArgumentList.Add(stateFlag);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (!string.IsNullOrWhiteSpace(stdout))
            Console.WriteLine(stdout.TrimEnd());

        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL (exit {proc.ExitCode})");
            if (!string.IsNullOrWhiteSpace(stderr))
                Console.Error.WriteLine(stderr.TrimEnd());
            return 1;
        }

        Console.WriteLine($"Done: {state} review posted to {fullRepo}#{pr}");
        return 0;
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
