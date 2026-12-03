using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertPrComment;

public sealed class UpsertPrCommentPlugin : IGavinPlugin
{
    public string Command => "upsert-pr-comment";
    public string Description => "Create or update a comment on a GitHub pull request";

    public string HelpText => """
        Usage:
          gavin upsert-pr-comment repo=<repo-name> pr=<number> body=<file> model=<model>
          gavin upsert-pr-comment repo=<repo-name> pr=<number> body=<file> model=<model> comment-id=<id>

        repo         Short repo name (e.g. sfclassic-service). Resolved as StoreFeeder/<repo>.
        pr           PR number.
        body         Path to a text/markdown file containing the comment body. Do not sign it, the
                     plugin appends "- Gavin, via <model>" itself and will not double it up if the
                     last non-empty line is already "- Gavin, via <anything>". A body signed with a
                     different model is posted as written, with a warning.
        model        Required. The name of the model you are running as, e.g. claude-opus-5-5. It
                     goes into the sign-off. Letters, digits, '.', '-', '_', '/', ':' and spaces, at
                     most 20 characters. Missing or invalid is refused before anything is posted.
        comment-id   Optional. If supplied, updates that comment instead of creating a new one.
                     The comment must belong to the authenticated user.

        Creates a new issue comment on the PR, or updates an existing one when comment-id is given.
        Prints the comment URL on success.

        Examples:
          gavin upsert-pr-comment repo=sfclassic-database pr=1096 body=C:/tmp/abandonware.md model=claude-opus-5-5
          gavin upsert-pr-comment repo=sfclassic-service pr=1481 body=C:/tmp/reply.md model=claude-opus-5-5 comment-id=5327189834
        """;

    private const string Org = "StoreFeeder";

    private readonly IGitHubRunner _gh;

    public UpsertPrCommentPlugin() : this(new GhCliRunner())
    {
    }

    public UpsertPrCommentPlugin(IGitHubRunner gh) => _gh = gh;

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
            return Error("Missing required argument. Need: repo=<name> pr=<number> body=<file> model=<model> [comment-id=<id>]");

        var model = ModelName.FromArgs(args);
        if (!model.IsValid)
            return Error(model.Refusal);

        if (!int.TryParse(pr, out _))
            return Error($"pr must be a number, got '{pr}'");

        if (!File.Exists(bodyPath))
            return Error($"Body file not found: {bodyPath}");

        if (commentId is not null && !long.TryParse(commentId, out _))
            return Error($"comment-id must be a number, got '{commentId}'");

        var fullRepo = $"{Org}/{repo}";
        var signed = Signature.Apply(await File.ReadAllTextAsync(bodyPath), model.Model!);
        foreach (var warning in signed.Warnings)
            Console.Error.WriteLine(warning);
        var body = signed.Text;

        var mentionBlock = MentionGuard.BlockIfMentionsFound(body, $"{fullRepo}#{pr}");
        if (mentionBlock >= 0)
            return mentionBlock;

        if (commentId is not null)
            return await UpdateCommentAsync(fullRepo, commentId, body);

        return await CreateCommentAsync(fullRepo, pr, body);
    }

    private async Task<int> CreateCommentAsync(string fullRepo, string pr, string body)
    {
        Console.WriteLine($"Posting comment on {fullRepo}#{pr}");

        return await RunAndReportAsync(
            ["pr", "comment", pr, "--repo", fullRepo, "--body", body],
            "comment");
    }

    private async Task<int> UpdateCommentAsync(string fullRepo, string commentId, string body)
    {
        Console.WriteLine($"Updating comment {commentId} on {fullRepo}");

        return await RunAndReportAsync(
            [
                "api",
                $"repos/{fullRepo}/issues/comments/{commentId}",
                "--method",
                "PATCH",
                "--raw-field",
                $"body={body}",
            ],
            "update");
    }

    private async Task<int> RunAndReportAsync(IReadOnlyList<string> args, string verb)
    {
        var result = await _gh.RunAsync(args);

        if (result.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL (exit {result.ExitCode})");
            if (!string.IsNullOrWhiteSpace(result.Stderr))
                Console.Error.WriteLine(result.Stderr.TrimEnd());
            return 1;
        }

        var url = TryExtractUrl(result.Stdout);
        if (url is not null)
            Console.WriteLine(url);
        else if (!string.IsNullOrWhiteSpace(result.Stdout))
            Console.WriteLine(result.Stdout.TrimEnd());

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
