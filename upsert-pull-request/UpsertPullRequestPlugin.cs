using System.Diagnostics;
using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertPullRequest;

public sealed class UpsertPullRequestPlugin : IGavinPlugin
{
    public string Command => "upsert-pull-request";
    public string Description => "Create or update a GitHub pull request (detects repo/base/branch from git)";

    public string HelpText => """
        Usage:
          gavin upsert-pull-request title=<title> body=<body-file> [repo=<owner/repo>] [base=<branch>] [head=<branch>]

        title and body are required. repo, base, head are detected from git when omitted.

        title  PR title. Must not contain an em dash.
        body   Path to a file containing the PR body. Must not contain an em dash.
        repo   GitHub owner/repo slug (e.g. StoreFeeder/sfclassic-service).
        base   Base branch (default: origin/HEAD).
        head   Head branch (default: current branch).

        Creates the PR if none exists for the head branch; updates the existing one otherwise.
        Never pushes -- if the branch is not on origin, gh fails and this reports it.

        The only AB#<digits> allowed in the title or body is the head branch's own number.
        Any other one is refused, because Azure DevOps turns it into a pull request link on
        that work item. There is no override.
        """;

    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";
    private const string GitExe = @"C:\Program Files\Git\cmd\git.exe";
    private const string EmDash = "\u2014";

    public async Task<int> RunAsync(string[] args)
    {
        string? title = null, bodyPath = null, repo = null, baseBranch = null, head = null;

        foreach (var arg in args)
        {
            if (arg.StartsWith("title=", StringComparison.OrdinalIgnoreCase))
                title = arg[6..];
            else if (arg.StartsWith("body=", StringComparison.OrdinalIgnoreCase))
                bodyPath = arg[5..];
            else if (arg.StartsWith("repo=", StringComparison.OrdinalIgnoreCase))
                repo = arg[5..];
            else if (arg.StartsWith("base=", StringComparison.OrdinalIgnoreCase))
                baseBranch = arg[5..];
            else if (arg.StartsWith("head=", StringComparison.OrdinalIgnoreCase))
                head = arg[5..];
        }

        if (title is null)
            return Error("Missing required argument: title=<title>");
        if (bodyPath is null)
            return Error("Missing required argument: body=<body-file>");
        if (!File.Exists(bodyPath))
            return Error($"Body file not found: {bodyPath}");

        if (title.Contains(EmDash))
            return Error("title contains an em dash -- replace it.");

        var bodyText = await File.ReadAllTextAsync(bodyPath);
        if (bodyText.Contains(EmDash))
            return Error($"{bodyPath} contains an em dash -- replace it and re-run.");

        var mentionBlock = MentionGuard.BlockIfMentionsFound(bodyText, "PR body");
        if (mentionBlock >= 0)
            return mentionBlock;

        var titleMentionBlock = MentionGuard.BlockIfMentionsFound(title, "PR title");
        if (titleMentionBlock >= 0)
            return titleMentionBlock;

        // Detect head branch from git if not given.
        if (head is null)
        {
            var (headOut, _, headExit) = await RunAsync(GitExe, ["branch", "--show-current"]);
            if (headExit != 0 || string.IsNullOrWhiteSpace(headOut))
                return Error("Could not determine the current branch -- pass head=<branch>");
            head = headOut.Trim();
        }

        var ownNumber = WorkItemLinkGuard.OwnNumberFromBranch(head);

        var titleTokenBlock = WorkItemLinkGuard.BlockIfForeignTokensFound(title, ownNumber, head, "PR title");
        if (titleTokenBlock >= 0)
            return titleTokenBlock;

        var bodyTokenBlock = WorkItemLinkGuard.BlockIfForeignTokensFound(bodyText, ownNumber, head, "PR body");
        if (bodyTokenBlock >= 0)
            return bodyTokenBlock;

        // Detect repo slug from origin if not given.
        if (repo is null)
        {
            var (urlOut, _, urlExit) = await RunAsync(GitExe, ["remote", "get-url", "origin"]);
            if (urlExit != 0 || string.IsNullOrWhiteSpace(urlOut))
                return Error("No origin remote -- pass repo=<owner/repo>");
            var url = urlOut.Trim().TrimEnd('/');
            if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                url = url[..^4];
            var ghIdx = url.IndexOf("github.com", StringComparison.OrdinalIgnoreCase);
            if (ghIdx < 0)
                return Error($"origin is not a github.com remote ({url}) -- pass repo=<owner/repo>");
            repo = url[(ghIdx + "github.com".Length)..].TrimStart('/', ':');
        }

        // Detect base branch from origin/HEAD if not given.
        if (baseBranch is null)
        {
            var (baseOut, _, baseExit) = await RunAsync(GitExe, ["rev-parse", "--abbrev-ref", "origin/HEAD"]);
            if (baseExit == 0 && !string.IsNullOrWhiteSpace(baseOut))
            {
                var raw = baseOut.Trim();
                baseBranch = raw.StartsWith("origin/") ? raw["origin/".Length..] : raw;
            }
        }
        if (baseBranch is null)
            return Error("Could not determine base branch -- pass base=<branch>");

        // Check for existing open PR on this head branch.
        var (prNumOut, prNumErr, prNumExit) = await RunAsync(GhExe, ["pr", "view", head, "--repo", repo, "--json", "number"]);

        int? existingPr = null;
        if (prNumExit == 0 && !string.IsNullOrWhiteSpace(prNumOut))
        {
            try
            {
                using var doc = JsonDocument.Parse(prNumOut);
                if (doc.RootElement.TryGetProperty("number", out var numEl))
                    existingPr = numEl.GetInt32();
            }
            catch { /* not parseable -- treat as no existing PR */ }
        }

        if (existingPr.HasValue)
        {
            Console.WriteLine($"Updating PR #{existingPr} on {repo} ({head} -> {baseBranch})");
            var (_, editErr, editExit) = await RunAsync(GhExe, ["pr", "edit", existingPr.Value.ToString(), "--repo", repo, "--title", title, "--body-file", bodyPath]);
            if (editExit != 0)
            {
                Console.Error.WriteLine($"FAIL updating PR #{existingPr} on {repo}:");
                if (!string.IsNullOrWhiteSpace(editErr))
                    Console.Error.WriteLine(editErr.TrimEnd());
                return 1;
            }
            var (urlOut2, _, _) = await RunAsync(GhExe, ["pr", "view", existingPr.Value.ToString(), "--repo", repo, "--json", "url", "--jq", ".url"]);
            Console.WriteLine(urlOut2.Trim());
        }
        else
        {
            Console.WriteLine($"Creating PR on {repo} ({head} -> {baseBranch})");
            var (createOut, createErr, createExit) = await RunAsync(GhExe, ["pr", "create", "--repo", repo, "--base", baseBranch, "--head", head, "--title", title, "--body-file", bodyPath]);
            if (createExit != 0)
            {
                Console.Error.WriteLine($"FAIL creating PR on {repo} ({head} -> {baseBranch}):");
                if (!string.IsNullOrWhiteSpace(createErr))
                    Console.Error.WriteLine(createErr.TrimEnd());
                return 1;
            }
            Console.WriteLine(createOut.TrimEnd());
        }

        return 0;
    }

    private static async Task<(string stdout, string stderr, int exitCode)> RunAsync(string exe, IEnumerable<string> arguments)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
            psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (stdout, stderr, proc.ExitCode);
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
