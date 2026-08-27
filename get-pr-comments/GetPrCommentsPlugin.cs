using System.Diagnostics;
using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.GetPrComments;

public sealed class GetPrCommentsPlugin : IGavinPlugin
{
    public string Command => "get-pr-comments";
    public string Description => "Fetch PR review comments and issue comments in a compact, readable format";

    public string HelpText => """
        Usage:
          gavin get-pr-comments repo=<repo-name> pr=<number> [type=<all|reviews|issues>]

        repo   Short repo name (e.g. sfclassic-service). Resolved as StoreFeeder/<repo>.
        pr     PR number.
        type   What to fetch: reviews (inline review comments), issues (top-level PR comments),
               or all (both). Default: all.

        Output is TSV: author, type, file (or -), date, body-preview (first 200 chars, one line).
        """;

    private const string Org = "StoreFeeder";
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<int> RunAsync(string[] args)
    {
        string? repo = null, pr = null;
        var type = "all";

        foreach (var arg in args)
        {
            if (arg.StartsWith("repo=", StringComparison.OrdinalIgnoreCase))
                repo = arg[5..];
            else if (arg.StartsWith("pr=", StringComparison.OrdinalIgnoreCase))
                pr = arg[3..];
            else if (arg.StartsWith("type=", StringComparison.OrdinalIgnoreCase))
                type = arg[5..].ToLowerInvariant();
        }

        if (repo is null || pr is null)
            return Error("Missing required argument. Need: repo=<name> pr=<number> [type=<all|reviews|issues>]");

        if (!int.TryParse(pr, out _))
            return Error($"pr must be a number, got '{pr}'");

        if (type is not "all" and not "reviews" and not "issues")
            return Error($"Invalid type '{type}'. Must be: all, reviews, issues");

        var fullRepo = $"{Org}/{repo}";
        var rows = new List<CommentRow>();

        if (type is "all" or "reviews")
        {
            var reviewJson = await FetchAsync(fullRepo, $"repos/{fullRepo}/pulls/{pr}/comments");
            if (reviewJson is null) return 1;
            rows.AddRange(ParseReviewComments(reviewJson));
        }

        if (type is "all" or "issues")
        {
            var issueJson = await FetchAsync(fullRepo, $"repos/{fullRepo}/issues/{pr}/comments");
            if (issueJson is null) return 1;
            rows.AddRange(ParseIssueComments(issueJson));
        }

        rows.Sort((a, b) => string.Compare(a.Date, b.Date, StringComparison.Ordinal));

        Console.WriteLine($"author\ttype\tfile\tdate\tbody");
        foreach (var row in rows)
            Console.WriteLine($"{row.Author}\t{row.Type}\t{row.File}\t{row.Date}\t{row.BodyPreview}");

        Console.Error.WriteLine($"{rows.Count} comments");
        return 0;
    }

    public static List<CommentRow> ParseReviewComments(string json)
    {
        var rows = new List<CommentRow>();
        using var doc = JsonDocument.Parse(json);

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var author = el.GetProperty("user").GetProperty("login").GetString() ?? "";

            var body = el.GetProperty("body").GetString() ?? "";
            var path = el.TryGetProperty("path", out var p) ? p.GetString() ?? "-" : "-";
            var date = el.TryGetProperty("created_at", out var d) ? d.GetString()?[..10] ?? "" : "";
            var replyTo = el.TryGetProperty("in_reply_to_id", out var r) ? r.GetInt64().ToString() : "";

            rows.Add(new CommentRow
            {
                Author = author,
                Type = replyTo == "" ? "review" : "reply",
                File = path,
                Date = date,
                BodyPreview = OneLine(body, 200),
            });
        }

        return rows;
    }

    public static List<CommentRow> ParseIssueComments(string json)
    {
        var rows = new List<CommentRow>();
        using var doc = JsonDocument.Parse(json);

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var author = el.GetProperty("user").GetProperty("login").GetString() ?? "";

            var body = el.GetProperty("body").GetString() ?? "";
            var date = el.TryGetProperty("created_at", out var d) ? d.GetString()?[..10] ?? "" : "";

            rows.Add(new CommentRow
            {
                Author = author,
                Type = "issue",
                File = "-",
                Date = date,
                BodyPreview = OneLine(body, 200),
            });
        }

        return rows;
    }

    public static string OneLine(string text, int maxLength)
    {
        var cleaned = text
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ');

        while (cleaned.Contains("  "))
            cleaned = cleaned.Replace("  ", " ");

        cleaned = cleaned.Trim();

        return cleaned.Length <= maxLength
            ? cleaned
            : cleaned[..maxLength];
    }

    private static async Task<string?> FetchAsync(string fullRepo, string endpoint)
    {
        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("api");
        psi.ArgumentList.Add(endpoint);
        psi.ArgumentList.Add("--paginate");

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL fetching {endpoint} (exit {proc.ExitCode})");
            if (!string.IsNullOrWhiteSpace(stderr))
                Console.Error.WriteLine(stderr.TrimEnd());
            return null;
        }

        return stdout;
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}

public sealed class CommentRow
{
    public required string Author { get; init; }
    public required string Type { get; init; }
    public required string File { get; init; }
    public required string Date { get; init; }
    public required string BodyPreview { get; init; }
}
