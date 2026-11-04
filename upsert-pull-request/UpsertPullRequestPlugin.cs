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
          gavin upsert-pull-request title=<title> body=<body-file> [repo=<owner/repo>] [base=<branch>] [head=<branch>] [draft=true|false]

        title and body are required. repo, base, head are detected from git when omitted.

        title  PR title. Must not contain an em dash.
        body   Path to a file containing the PR body. Must not contain an em dash.
        repo   GitHub owner/repo slug (e.g. StoreFeeder/sfclassic-service).
        base   Base branch (default: origin/HEAD).
        head   Head branch (default: current branch).
        draft  true creates a new PR as a draft, or converts an existing one back to draft.
               false creates a new PR ready for review, or marks an existing one ready.
               Omit it and an existing PR keeps whichever it already is.

        Creates the PR if none exists for the head branch; updates the existing one otherwise.
        Never pushes -- if the branch is not on origin, gh fails and this reports it.

        draft= on a merged or closed PR is refused before anything is written, because neither
        can be moved in or out of draft. Re-run without draft= to update the title and body alone.

        A PR already in the state draft= asks for is left alone rather than re-sent.

        The last line of output says whether the PR is draft or ready for review, read back from
        GitHub after the change rather than assumed from what was sent.

        The only AB#<digits> allowed in the title or body is the head branch's own number.
        Any other one is refused, because Azure DevOps turns it into a pull request link on
        that work item. There is no override.

        Examples:
          gavin upsert-pull-request title="AB#126148 Add the preview" body=C:/tmp/pr.md draft=true
          gavin upsert-pull-request title="AB#126148 Add the preview" body=C:/tmp/pr.md draft=false
        """;

    private const string GitExe = @"C:\Program Files\Git\cmd\git.exe";

    private readonly IGitHubRunner _gh;

    public UpsertPullRequestPlugin() : this(new GhCliRunner())
    {
    }

    public UpsertPullRequestPlugin(IGitHubRunner gh) => _gh = gh;

    public async Task<int> RunAsync(string[] args)
    {
        string? title = null, bodyPath = null, repo = null, baseBranch = null, head = null;
        var draft = DraftArgument.Absent;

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
            else if (arg.StartsWith("draft=", StringComparison.OrdinalIgnoreCase))
                draft = DraftArgument.Parse(arg[6..]);
        }

        if (!draft.IsUnderstood)
            return Error(draft.Rejection);

        if (title is null)
            return Error("Missing required argument: title=<title>");
        if (bodyPath is null)
            return Error("Missing required argument: body=<body-file>");
        if (!File.Exists(bodyPath))
            return Error($"Body file not found: {bodyPath}");

        if (EmDashGuard.Contains(title))
            return Error("title contains an em dash -- replace it.");

        var bodyText = await File.ReadAllTextAsync(bodyPath);
        if (EmDashGuard.Contains(bodyText))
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
            var (headOut, _, headExit) = await RunGitAsync(["branch", "--show-current"]);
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
            var (urlOut, _, urlExit) = await RunGitAsync(["remote", "get-url", "origin"]);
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
            var (baseOut, _, baseExit) = await RunGitAsync(["rev-parse", "--abbrev-ref", "origin/HEAD"]);
            if (baseExit == 0 && !string.IsNullOrWhiteSpace(baseOut))
            {
                var raw = baseOut.Trim();
                baseBranch = raw.StartsWith("origin/") ? raw["origin/".Length..] : raw;
            }
        }
        if (baseBranch is null)
            return Error("Could not determine base branch -- pass base=<branch>");

        // Check for existing open PR on this head branch.
        var existing = await ReadPullRequestAsync(head, repo);

        if (existing.Exists)
        {
            if (draft.AsksForAChange && !existing.IsOpen)
                return Error($"PR #{existing.Number} is {existing.State.ToLowerInvariant()}, so its draft state cannot be changed. Re-run without draft= to update the title and body alone.");

            Console.WriteLine($"Updating PR #{existing.Number} on {repo} ({head} -> {baseBranch})");
            var edit = await _gh.RunAsync(["pr", "edit", existing.Number.ToString(), "--repo", repo, "--title", title, "--body-file", bodyPath]);
            if (edit.ExitCode != 0)
            {
                Console.Error.WriteLine($"FAIL updating PR #{existing.Number} on {repo}:");
                if (!string.IsNullOrWhiteSpace(edit.Stderr))
                    Console.Error.WriteLine(edit.Stderr.TrimEnd());
                return 1;
            }

            if (draft.AsksForAChange && draft.AsksForDraft != existing.IsDraft)
            {
                var toggle = draft.AsksForDraft
                    ? await _gh.RunAsync(["pr", "ready", existing.Number.ToString(), "--repo", repo, "--undo"])
                    : await _gh.RunAsync(["pr", "ready", existing.Number.ToString(), "--repo", repo]);

                if (toggle.ExitCode != 0)
                {
                    Console.Error.WriteLine($"FAIL changing the draft state of PR #{existing.Number} on {repo}:");
                    if (!string.IsNullOrWhiteSpace(toggle.Stderr))
                        Console.Error.WriteLine(toggle.Stderr.TrimEnd());
                    return 1;
                }
            }

            return await ReportAsync(head, repo, existing.Url, existing.Number);
        }

        Console.WriteLine($"Creating PR on {repo} ({head} -> {baseBranch})");
        var create = draft.AsksForDraft
            ? await _gh.RunAsync(["pr", "create", "--repo", repo, "--base", baseBranch, "--head", head, "--title", title, "--body-file", bodyPath, "--draft"])
            : await _gh.RunAsync(["pr", "create", "--repo", repo, "--base", baseBranch, "--head", head, "--title", title, "--body-file", bodyPath]);

        if (create.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL creating PR on {repo} ({head} -> {baseBranch}):");
            if (!string.IsNullOrWhiteSpace(create.Stderr))
                Console.Error.WriteLine(create.Stderr.TrimEnd());
            return 1;
        }

        return await ReportAsync(head, repo, create.Stdout.Trim(), 0);
    }

    private async Task<int> ReportAsync(string head, string repo, string fallbackUrl, int fallbackNumber)
    {
        var confirmed = await ReadPullRequestAsync(head, repo);

        if (!confirmed.Exists)
        {
            Console.WriteLine(fallbackUrl);
            Console.Error.WriteLine("Could not read the pull request back, so its draft state is unconfirmed.");
            return 1;
        }

        Console.WriteLine(confirmed.Url.Length > 0 ? confirmed.Url : fallbackUrl);
        Console.WriteLine($"PR #{(confirmed.Number > 0 ? confirmed.Number : fallbackNumber)} is {confirmed.ReviewReadiness}");
        return 0;
    }

    private async Task<PullRequestState> ReadPullRequestAsync(string head, string repo)
    {
        var view = await _gh.RunAsync(["pr", "view", head, "--repo", repo, "--json", "number,state,isDraft,url"]);
        if (view.ExitCode != 0 || string.IsNullOrWhiteSpace(view.Stdout))
            return PullRequestState.None;

        try
        {
            using var doc = JsonDocument.Parse(view.Stdout);
            var root = doc.RootElement;

            if (!root.TryGetProperty("number", out var numberElement) || !numberElement.TryGetInt32(out var number))
                return PullRequestState.None;

            var state = root.TryGetProperty("state", out var stateElement) ? stateElement.GetString() ?? "" : "";
            var isDraft = root.TryGetProperty("isDraft", out var draftElement) && draftElement.ValueKind == JsonValueKind.True;
            var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";

            return new PullRequestState(true, number, state, isDraft, url);
        }
        catch (JsonException)
        {
            return PullRequestState.None;
        }
    }

    private static async Task<(string stdout, string stderr, int exitCode)> RunGitAsync(IEnumerable<string> arguments)
    {
        var psi = new ProcessStartInfo(GitExe)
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
