using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gavin.Sdk;

namespace Gavin.Plugins.ListPrs;

public sealed class ListPrsPlugin : IGavinPlugin
{
    public string Command => "list-prs";
    public string Description => "List PRs across repos with an accurate, computed review status -- TSV output";

    public string HelpText => """
        Usage:
          gavin list-prs [repos=<repo1,repo2,...>] [--org=<org>] [--state=open|all] [--include-drafts]
                          [--needs-attention] [--max-age-days=N] [--reviewer=<login>] [--needs-my-review] [--limit=N]

        Fetches PRs directly via `gh pr list` per repo, not `gh search prs`. The search-index
        `review:` qualifier has been observed to miss reviews that are current and match the PR's
        head commit, so this reads each repo's real PR/review data and computes status itself:

          changes-requested-current   a human review requests changes, at the PR's current head
          approved-current            a human review approves, at the PR's current head
          stale-review                was approved or had changes requested, but the head moved
                                       since (new commits, or the review was dismissed) -- re-review
          commented-only              only comment-only reviews exist, never a formal verdict
          unreviewed                  no human review at all

        Options:
          repos=<r1,r2,...>     Comma-delimited repo names. When omitted, every non-archived,
                                 non-fork repo in --org is scanned.
          --org=<org>           GitHub org (default StoreFeeder).
          --state=<state>       PR state to list: open (default) or all.
          --include-drafts      Include draft PRs (excluded by default).
          --needs-attention     Only print unreviewed / stale-review / commented-only rows.
          --max-age-days=N      Only PRs created within the last N days.
          --reviewer=<login>    Add a `reviewer_status` column scoped to this login:
                                   never                    this person has never reviewed it
                                   current-approved         their approval matches the current head
                                   current-changes-requested their changes-requested matches the current head
                                   stale                    they gave a formal verdict before, but not at head
                                   commented-only           they only ever left comments, no verdict
          --needs-my-review     Requires --reviewer=. Only print rows where nobody has given a
                                 formal verdict yet (unreviewed/commented-only) OR this reviewer's
                                 own last verdict is stale -- i.e. "needs a first review, or needs
                                 me specifically to look again". Ignores other reviewers' staleness.
          --limit=N             Max PRs fetched per repo (default 1000). `gh pr list` returns
                                 newest-first, so a repo holding more than this loses its oldest.
                                 A repo returning exactly the limit is reported as
                                 `truncated_repos:` in the summary and warned about on stderr.

        Output: TSV -- repo, pr, status, age_days, updated_days_ago, author, title, url
        (plus reviewer_status as a final column when --reviewer= is given).
        A summary line and header row are printed first. Bot authors and bot reviews
        (copilot, codex, anything named *-bot or *[bot]) are ignored throughout,
        except dependabot, whose version-bump PRs are included so review agents
        can build-test them.
        """;

    private const string DefaultOrg = "StoreFeeder";
    private const int DefaultLimit = 1000;
    private const int MaxConcurrency = 8;

    public async Task<int> RunAsync(string[] args)
    {
        var org = DefaultOrg;
        var state = "open";
        var limit = DefaultLimit;
        var includeDrafts = false;
        var needsAttentionOnly = false;
        var needsMyReview = false;
        int? maxAgeDays = null;
        string? reviewer = null;
        List<string>? repos = null;

        foreach (var arg in args)
        {
            if (arg.StartsWith("--org=", StringComparison.OrdinalIgnoreCase))
                org = arg["--org=".Length..];
            else if (arg.StartsWith("--state=", StringComparison.OrdinalIgnoreCase))
                state = arg["--state=".Length..];
            else if (arg.StartsWith("--limit=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--limit=".Length..], out limit) || limit < 1)
                    return Error($"--limit must be a positive integer, got '{arg}'");
            }
            else if (arg.StartsWith("--max-age-days=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--max-age-days=".Length..], out var days) || days < 1)
                    return Error($"--max-age-days must be a positive integer, got '{arg}'");
                maxAgeDays = days;
            }
            else if (arg.StartsWith("--reviewer=", StringComparison.OrdinalIgnoreCase))
                reviewer = arg["--reviewer=".Length..];
            else if (arg.Equals("--include-drafts", StringComparison.OrdinalIgnoreCase))
                includeDrafts = true;
            else if (arg.Equals("--needs-attention", StringComparison.OrdinalIgnoreCase))
                needsAttentionOnly = true;
            else if (arg.Equals("--needs-my-review", StringComparison.OrdinalIgnoreCase))
                needsMyReview = true;
            else if (arg.StartsWith("repos=", StringComparison.OrdinalIgnoreCase))
                repos = [.. arg["repos=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            else
                return Error($"Unknown argument '{arg}'. Run 'gavin list-prs help' for usage.");
        }

        if (needsMyReview && reviewer is null)
            return Error("--needs-my-review requires --reviewer=<login>.");

        var repoNames = repos ?? await ListOrgRepos(org);
        if (repoNames.Count == 0)
        {
            Console.Error.WriteLine("No repos to scan.");
            return 1;
        }

        var rows = new ConcurrentBag<PrRow>();
        var errors = new ConcurrentBag<string>();
        var truncated = new ConcurrentBag<string>();
        using var throttle = new SemaphoreSlim(MaxConcurrency);

        var tasks = repoNames.Select(async repoName =>
        {
            await throttle.WaitAsync();
            try
            {
                var prs = await FetchRepoPrs(org, repoName, state, limit);

                if (FetchHitCeiling(prs.Count, limit))
                    truncated.Add(repoName);

                foreach (var pr in prs)
                {
                    if (ShouldSkipAuthor(pr.Author)) continue;
                    if (pr.IsDraft && !includeDrafts) continue;
                    rows.Add(ToRow(repoName, pr, reviewer));
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{repoName}: {ex.Message}");
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(tasks);

        var filtered = rows
            .Where(r => maxAgeDays is null || r.AgeDays < maxAgeDays)
            .Where(r => !needsAttentionOnly || NeedsAttention(r.Status))
            .Where(r => !needsMyReview || NeedsMyReview(r.Status, r.ReviewerStatus))
            .OrderBy(r => r.Repo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Number)
            .ToList();

        var flags = string.Concat(
            needsAttentionOnly ? " needs-attention-only" : "",
            maxAgeDays is not null ? $" max-age-days:{maxAgeDays}" : "",
            reviewer is not null ? $" reviewer:{reviewer}" : "",
            needsMyReview ? " needs-my-review-only" : "");
        Console.WriteLine($"prs:{filtered.Count} org:{org} repos_scanned:{repoNames.Count} state:{state}{flags}");
        if (!truncated.IsEmpty)
            Console.WriteLine($"truncated_repos:{truncated.Count} -- {string.Join(",", truncated.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))} returned exactly --limit={limit} PRs, so the OLDEST are missing from this list. Rerun with a higher --limit.");
        if (!errors.IsEmpty)
            Console.WriteLine($"repo_errors:{errors.Count} -- rerun with repos=<name> to see the failure for a specific one");
        Console.WriteLine(reviewer is null
            ? "repo\tpr\tstatus\tage_days\tupdated_days_ago\tauthor\ttitle\turl"
            : "repo\tpr\tstatus\tage_days\tupdated_days_ago\tauthor\ttitle\turl\treviewer_status");

        foreach (var r in filtered)
        {
            var line = $"{r.Repo}\t{r.Number}\t{r.Status}\t{r.AgeDays}\t{r.UpdatedDaysAgo}\t{r.Author}\t{r.Title}\t{r.Url}";
            Console.WriteLine(reviewer is null ? line : $"{line}\t{r.ReviewerStatus}");
        }

        foreach (var t in truncated.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
            Console.Error.WriteLine($"warning: {t} returned exactly {limit} PRs, the fetch ceiling, so its oldest PRs are absent from this list. Rerun with --limit={limit * 2} or higher.");

        foreach (var e in errors)
            Console.Error.WriteLine($"warning: gh pr list failed for {e}");

        return 0;
    }

    private static bool NeedsAttention(string status) =>
        status is "unreviewed" or "stale-review" or "commented-only";

    private static bool NeedsMyReview(string status, string? reviewerStatus) =>
        status is "unreviewed" or "commented-only" || reviewerStatus == "stale";

    private static async Task<List<string>> ListOrgRepos(string org)
    {
        var (exitCode, stdout, stderr) = await RunProcess("gh",
            "repo", "list", org,
            "--limit", "500",
            "--json", "name,isArchived,isFork");

        if (exitCode != 0)
        {
            Console.Error.WriteLine("gh repo list failed:");
            Console.Error.WriteLine(stderr);
            return [];
        }

        var repoList = JsonSerializer.Deserialize<List<GhRepoListItem>>(stdout) ?? [];
        return [.. repoList.Where(r => !r.IsArchived && !r.IsFork).Select(r => r.Name)];
    }

    private static async Task<List<GhPrListItem>> FetchRepoPrs(string org, string repoName, string state, int limit)
    {
        var (exitCode, stdout, stderr) = await RunProcess("gh",
            "pr", "list",
            "--repo", $"{org}/{repoName}",
            "--state", state,
            "--limit", limit.ToString(),
            "--json", "number,title,author,createdAt,updatedAt,headRefOid,isDraft,url,reviews");

        if (exitCode != 0)
            throw new InvalidOperationException(stderr.Trim());

        return JsonSerializer.Deserialize<List<GhPrListItem>>(stdout) ?? [];
    }

    private static PrRow ToRow(string repoName, GhPrListItem pr, string? reviewer)
    {
        var now = DateTimeOffset.UtcNow;
        return new PrRow(
            repoName,
            pr.Number,
            ComputeStatus(pr),
            (int)(now - pr.CreatedAt).TotalDays,
            (int)(now - pr.UpdatedAt).TotalDays,
            Clean(pr.Author?.Login ?? "?"),
            Clean((pr.Title ?? "").Trim()),
            pr.Url ?? "",
            reviewer is null ? null : ComputeReviewerStatus(pr, reviewer));
    }

    private static string ComputeStatus(GhPrListItem pr)
    {
        var humanReviews = (pr.Reviews ?? []).Where(r => !IsBot(r.Author)).ToList();

        bool CurrentAt(string state) => humanReviews.Any(r => r.State == state && r.Commit?.Oid == pr.HeadRefOid);

        if (CurrentAt("CHANGES_REQUESTED")) return "changes-requested-current";
        if (CurrentAt("APPROVED")) return "approved-current";
        if (humanReviews.Any(r => r.State is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")) return "stale-review";
        if (humanReviews.Any(r => r.State == "COMMENTED")) return "commented-only";
        return "unreviewed";
    }

    private static string ComputeReviewerStatus(GhPrListItem pr, string reviewer)
    {
        var mine = (pr.Reviews ?? [])
            .Where(r => string.Equals(r.Author?.Login, reviewer, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (mine.Count == 0) return "never";

        bool CurrentAt(string state) => mine.Any(r => r.State == state && r.Commit?.Oid == pr.HeadRefOid);

        if (CurrentAt("CHANGES_REQUESTED")) return "current-changes-requested";
        if (CurrentAt("APPROVED")) return "current-approved";
        if (mine.Any(r => r.State is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")) return "stale";
        return "commented-only";
    }

    private static string Clean(string s) => s.Replace("\t", "    ").Replace("\n", " ").Replace("\r", "");

    public static bool IsBot(GhAuthor? author) =>
        author is null ||
        author.IsBot ||
        (author.Login?.Contains("[bot]", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (author.Login?.EndsWith("-bot", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (author.Login?.Contains("copilot", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (author.Login?.Contains("codex", StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsDependabot(GhAuthor? author) =>
        author?.Login?.Contains("dependabot", StringComparison.OrdinalIgnoreCase) ?? false;

    public static bool ShouldSkipAuthor(GhAuthor? author) => IsBot(author) && !IsDependabot(author);

    public static bool FetchHitCeiling(int fetchedCount, int limit) => fetchedCount >= limit;

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcess(string exe, params string[] processArgs)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in processArgs)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}

// --- DTOs ---

internal sealed record PrRow(
    string Repo,
    int Number,
    string Status,
    int AgeDays,
    int UpdatedDaysAgo,
    string Author,
    string Title,
    string Url,
    string? ReviewerStatus);

internal sealed record GhPrListItem(
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("author")] GhAuthor? Author,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("headRefOid")] string? HeadRefOid,
    [property: JsonPropertyName("isDraft")] bool IsDraft,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("reviews")] List<GhReview>? Reviews);

public sealed record GhAuthor(
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("is_bot")] bool IsBot);

internal sealed record GhReview(
    [property: JsonPropertyName("author")] GhAuthor? Author,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("commit")] GhCommit? Commit);

internal sealed record GhCommit(
    [property: JsonPropertyName("oid")] string? Oid);

internal sealed record GhRepoListItem(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("isArchived")] bool IsArchived,
    [property: JsonPropertyName("isFork")] bool IsFork);
