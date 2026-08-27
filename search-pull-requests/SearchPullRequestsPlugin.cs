using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gavin.Sdk;

namespace Gavin.Plugins.SearchPullRequests;

public sealed class SearchPullRequestsPlugin : IGavinPlugin
{
    public string Command => "search-pull-requests";
    public string Description => "Search GitHub pull requests across the StoreFeeder org";

    public string HelpText => """
        Usage:
          gavin search-pull-requests neglected [--days=N] [--max-days=N] [--org=<org>] [repos=<repo1,repo2,...>]

        Subcommands:
          neglected    Open, non-draft PRs with zero reviews, older than N days (default 3).

        Options:
          --days=N              Minimum age in days -- PRs younger than this are excluded (default 3).
          --max-days=N          Maximum age in days -- PRs older than this are excluded (default 90).
          --org=<org>           GitHub org to search (default StoreFeeder).
          repos=<r1,r2,...>     Comma-delimited list of repo names to include. When omitted, all repos are searched.

        Output: TSV -- repo, pr, age_days, author, title. Header row included.
        Sorted oldest first.
        """;

    private const string DefaultOrg = "StoreFeeder";
    private const int DefaultDays = 3;
    private const int DefaultMaxDays = 90;

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: gavin search-pull-requests <subcommand> [options]");
            Console.Error.WriteLine("Subcommands: neglected");
            return 1;
        }

        string org = DefaultOrg;
        int days = DefaultDays;
        int maxDays = DefaultMaxDays;
        HashSet<string>? repos = null;

        foreach (var arg in args.Skip(1))
        {
            if (arg.StartsWith("--days=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--days=".Length..], out days) || days < 1)
                    return Error($"--days must be a positive integer, got '{arg}'");
            }
            else if (arg.StartsWith("--max-days=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--max-days=".Length..], out maxDays) || maxDays < 1)
                    return Error($"--max-days must be a positive integer, got '{arg}'");
            }
            else if (arg.StartsWith("--org=", StringComparison.OrdinalIgnoreCase))
            {
                org = arg["--org=".Length..];
            }
            else if (arg.StartsWith("repos=", StringComparison.OrdinalIgnoreCase))
            {
                repos = arg["repos=".Length..]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        return args[0].ToLowerInvariant() switch
        {
            "neglected" => await Neglected(org, days, maxDays, repos),
            _ => Error($"Unknown subcommand '{args[0]}'. Available: neglected"),
        };
    }

    private async Task<int> Neglected(string org, int days, int maxDays, HashSet<string>? repos)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var maxCutoff = DateTimeOffset.UtcNow.AddDays(-maxDays);

        // gh search prs supports --review=none to filter for PRs with no reviews at all.
        // --draft=false excludes WIP PRs. We fetch createdAt and isDraft to post-filter.
        var (exitCode, stdout, stderr) = await RunProcess("gh",
            "search", "prs",
            $"--owner={org}",
            "--state=open",
            "--review=none",
            "--draft=false",
            "--limit=200",
            "--json", "number,title,repository,author,createdAt,isDraft");

        if (exitCode != 0)
        {
            Console.Error.WriteLine("gh search failed:");
            Console.Error.WriteLine(stderr);
            return 1;
        }

        var prs = JsonSerializer.Deserialize<List<GhPr>>(stdout) ?? [];

        var neglected = prs
            .Where(p => !IsBot(p.Author))
            .Where(p => !p.IsDraft)
            .Where(p => p.CreatedAt < cutoff)
            .Where(p => p.CreatedAt >= maxCutoff)
            .Where(p => repos is null || repos.Contains(p.Repository?.Name ?? ""))
            .OrderBy(p => p.CreatedAt)
            .ToList();

        var now = DateTimeOffset.UtcNow;
        Console.WriteLine($"neglected:{neglected.Count} org:{org} min:{days}d max:{maxDays}d");
        Console.WriteLine("repo\tpr\tage_days\treviews\tauthor\ttitle");

        foreach (var p in neglected)
        {
            var repo = Clean(p.Repository?.Name ?? "?");
            var author = Clean(p.Author?.Login ?? "?");
            var ageDays = (int)(now - p.CreatedAt).TotalDays;
            var title = Clean((p.Title ?? "").Trim());
            Console.WriteLine($"{repo}\t{p.Number}\t{ageDays}\t0\t{author}\t{title}");
        }

        return 0;
    }

    private static string Clean(string s) => s.Replace("\t", "    ");

    private static bool IsBot(GhAuthor? author) =>
        author is null ||
        author.IsBot ||
        (author.Login?.Contains("[bot]", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (author.Login?.EndsWith("-bot", StringComparison.OrdinalIgnoreCase) ?? false);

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

internal sealed record GhPr(
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("repository")] GhRepo? Repository,
    [property: JsonPropertyName("author")] GhAuthor? Author,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("isDraft")] bool IsDraft);

internal sealed record GhRepo(
    [property: JsonPropertyName("name")] string Name);

internal sealed record GhAuthor(
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("is_bot")] bool IsBot);
