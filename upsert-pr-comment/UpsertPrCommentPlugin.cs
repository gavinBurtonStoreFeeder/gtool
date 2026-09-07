using System.Diagnostics;
using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertPrComment;

public sealed class UpsertPrCommentPlugin : IGavinPlugin
{
    public string Command => "upsert-pr-comment";
    public string Description => "Create or update a comment on a GitHub pull request";

    public string HelpText => """
        Usage:
          gavin upsert-pr-comment repo=<repo-name> pr=<number> body=<file>
          gavin upsert-pr-comment repo=<repo-name> pr=<number> body=<file> comment-id=<id>

        repo         Short repo name (e.g. sfclassic-service). Resolved as StoreFeeder/<repo>.
        pr           PR number.
        body         Path to a text/markdown file containing the comment body.
        comment-id   Optional. If supplied, updates that comment instead of creating a new one.
                     The comment must belong to the authenticated user.

        Creates a new issue comment on the PR, or updates an existing one when comment-id is given.
        Prints the comment URL on success.

        Examples:
          gavin upsert-pr-comment repo=sfclassic-database pr=1096 body=C:/tmp/abandonware.md
          gavin upsert-pr-comment repo=sfclassic-service pr=1481 body=C:/tmp/reply.md comment-id=5327189834
        """;

    private const string Org = "StoreFeeder";
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<int> RunAsync(string[] args)
    {
        string? repo = null, pr = null, bodyPath = null, commentId = null;

        foreach (var arg in args)
        {
            if (arg.StartsWith("repo=", StringComparison.OrdinalIgnoreCase))
                repo = arg[5..];
            else if (arg.StartsWith("pr=", StringComparison.OrdinalIgnoreCase))
                pr = arg[3..];
            else if (arg.StartsWith("body=", StringComparison.OrdinalIgnoreCase))
                bodyPath = arg[5..];
            else if (arg.StartsWith("comment-id=", StringComparison.OrdinalIgnoreCase))
                commentId = arg[11..];
        }

        if (repo is null || pr is null || bodyPath is null)
            return Error("Missing required argument. Need: repo=<name> pr=<number> body=<file> [comment-id=<id>]");

        if (!int.TryParse(pr, out _))
            return Error($"pr must be a number, got '{pr}'");

        if (!File.Exists(bodyPath))
            return Error($"Body file not found: {bodyPath}");

        if (commentId is not null && !long.TryParse(commentId, out _))
            return Error($"comment-id must be a number, got '{commentId}'");

        var fullRepo = $"{Org}/{repo}";
        var body = await File.ReadAllTextAsync(bodyPath);

        var mentionBlock = MentionGuard.BlockIfMentionsFound(body, $"{fullRepo}#{pr}");
        if (mentionBlock >= 0)
            return mentionBlock;

        if (commentId is not null)
            return await UpdateCommentAsync(fullRepo, commentId, body);

        return await CreateCommentAsync(fullRepo, pr, body);
    }

    private static async Task<int> CreateCommentAsync(string fullRepo, string pr, string body)
    {
        Console.WriteLine($"Posting comment on {fullRepo}#{pr}");

        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("pr");
        psi.ArgumentList.Add("comment");
        psi.ArgumentList.Add(pr);
        psi.ArgumentList.Add("--repo");
        psi.ArgumentList.Add(fullRepo);
        psi.ArgumentList.Add("--body");
        psi.ArgumentList.Add(body);

        return await RunAndReportAsync(psi, "comment");
    }

    private static async Task<int> UpdateCommentAsync(string fullRepo, string commentId, string body)
    {
        Console.WriteLine($"Updating comment {commentId} on {fullRepo}");

        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("api");
        psi.ArgumentList.Add($"repos/{fullRepo}/issues/comments/{commentId}");
        psi.ArgumentList.Add("--method");
        psi.ArgumentList.Add("PATCH");
        psi.ArgumentList.Add("--raw-field");
        psi.ArgumentList.Add($"body={body}");

        return await RunAndReportAsync(psi, "update");
    }

    private static async Task<int> RunAndReportAsync(ProcessStartInfo psi, string verb)
    {
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL (exit {proc.ExitCode})");
            if (!string.IsNullOrWhiteSpace(stderr))
                Console.Error.WriteLine(stderr.TrimEnd());
            return 1;
        }

        var url = TryExtractUrl(stdout);
        if (url is not null)
            Console.WriteLine(url);
        else if (!string.IsNullOrWhiteSpace(stdout))
            Console.WriteLine(stdout.TrimEnd());

        Console.WriteLine($"Done: {verb} succeeded");
        return 0;
    }

    private static string? TryExtractUrl(string output)
    {
        var trimmed = output.Trim();
        if (trimmed.StartsWith("https://"))
            return trimmed;

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.TryGetProperty("html_url", out var htmlUrl))
                return htmlUrl.GetString();
        }
        catch
        {
            // not JSON, that's fine
        }

        return null;
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
