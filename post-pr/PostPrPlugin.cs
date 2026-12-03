using Gavin.Sdk;

namespace Gavin.Plugins.PostPr;

public sealed class PostPrPlugin : IGavinPlugin
{
    public string Command => "post-code-review";
    public string Description => "Post a code review to a GitHub pull request (approve, request-changes, or comment)";

    public string HelpText => """
        Usage:
          gavin post-code-review repo=<repo-name> pr=<number> path=<body-file> state=<approve|request-changes|comment> model=<model>
          gavin post-code-review repo=<r> pr=<n> path=<body-file> state=<s> model=<m> comments=<comments-file>
          gavin post-code-review repo=<r> pr=<n> path=<body-file> state=<s> model=<m> comments=<c> --dry-run

        repo       Short repo name (e.g. sfclassic-service). Resolved as StoreFeeder/<repo>.
        pr         PR number.
        path       Path to a text file containing the review summary body. Do not sign it, the
                   plugin appends "- Gavin, via <model>" to the summary itself and will not double
                   it up if the last non-empty line is already "- Gavin, via <anything>". A summary
                   signed with a different model is posted as written, with a warning. Inline
                   comments are left unsigned.
        state      One of: approve, request-changes, comment.
        model      Required, --dry-run included. The name of the model you are running as, e.g.
                   claude-opus-5-5. It goes into the sign-off. Letters, digits, '.', '-', '_', '/',
                   ':' and spaces, at most 20 characters. Missing or invalid is refused before
                   anything is posted.
        comments   Optional. Path to a file of per-file, per-line comments (format below).
        --dry-run  Print what would be posted, signature included, and post nothing.

        The summary and every inline comment are submitted in ONE call, so a review never lands
        half-posted. There is no separate "comments to follow" step.

        Comments file format. Markdown, not JSON, so nothing has to be escaped:

          ## src/Foo.cs:123
          The unit here is grams, not kilograms.

          ## src/Foo.cs:45-52
          This block repeats what the method name already says.

          ## src/Foo.cs:60 LEFT
          A comment on a line this PR removed.

        A header is "## <path>:<line>", a range is "<start>-<end>", and the side defaults to
        RIGHT. Any other "## ..." line is body text, so a heading inside a comment is safe.
        Paths are repo-relative, exactly as GitHub shows them.

        GitHub only accepts a comment on a line the diff actually touches. A line outside the
        diff is rejected with HTTP 422 and nothing is posted.
        """;

    private const string Org = "StoreFeeder";

    private readonly IGitHubRunner _gh;

    public PostPrPlugin() : this(new GhCliRunner())
    {
    }

    public PostPrPlugin(IGitHubRunner gh) => _gh = gh;

    public async Task<int> RunAsync(string[] args)
    {
        string? repo = null, pr = null, path = null, state = null, commentsPath = null;
        var dryRun = false;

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
            else if (arg.StartsWith("comments=", StringComparison.OrdinalIgnoreCase))
                commentsPath = arg[9..];
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
                dryRun = true;
        }

        if (repo is null || pr is null || path is null || state is null)
            return Error("Missing required argument. Need: repo=<name> pr=<number> path=<file> state=<approve|request-changes|comment> model=<model>");

        var model = ModelName.FromArgs(args);
        if (!model.IsValid)
            return Error(model.Refusal);

        if (!int.TryParse(pr, out _))
            return Error($"pr must be a number, got '{pr}'");

        if (!File.Exists(path))
            return Error($"Body file not found: {path}");

        if (ReviewPayload.EventFor(state) is null)
            return Error($"Invalid state '{state}'. Must be: approve, request-changes, comment");

        var fullRepo = $"{Org}/{repo}";
        var signed = Signature.Apply(await File.ReadAllTextAsync(path), model.Model!);
        foreach (var warning in signed.Warnings)
            Console.Error.WriteLine(warning);
        var body = signed.Text;

        var comments = Array.Empty<InlineComment>() as IReadOnlyList<InlineComment>;

        if (commentsPath is not null)
        {
            if (!File.Exists(commentsPath))
                return Error($"Comments file not found: {commentsPath}");

            var parsed = InlineCommentFile.Parse(await File.ReadAllTextAsync(commentsPath));

            if (!parsed.IsValid)
            {
                Console.Error.WriteLine($"Comments file has {parsed.Errors.Count} problem(s), nothing posted:");

                foreach (var e in parsed.Errors)
                    Console.Error.WriteLine($"  {e}");

                return 1;
            }

            comments = parsed.Comments;
        }

        // Before the dry-run branch: a preview that passes gets posted for real next.
        var mentions = MentionGate.Scan(body, comments);

        if (mentions.Count > 0)
        {
            Console.Error.WriteLine($"BLOCKED: agent mention(s) that would trigger a bot response, in {mentions.Count} place(s). Nothing was posted to {fullRepo}#{pr}.");

            foreach (var finding in mentions)
                Console.Error.WriteLine($"  {finding.Location}: {string.Join(", ", finding.Mentions)}");

            Console.Error.WriteLine("Remove them and retry.");
            return 1;
        }

        var apiPath = $"repos/{fullRepo}/pulls/{pr}/reviews";
        var json = ReviewPayload.Build(body, state, comments);

        if (dryRun)
        {
            Console.WriteLine($"DRY RUN. Would POST {apiPath}");
            Console.WriteLine($"  state: {state}");
            Console.WriteLine($"  inline comments: {comments.Count}");

            foreach (var c in comments)
                Console.WriteLine($"    {c.Path}:{Describe(c)} [{c.Side}]");

            Console.WriteLine();
            Console.WriteLine(json);
            return 0;
        }

        var inlineNote = comments.Count == 0 ? "" : $" with {comments.Count} inline comment(s)";
        Console.WriteLine($"Posting {state} review to {fullRepo}#{pr}{inlineNote}");

        var result = await _gh.PostJsonAsync(apiPath, json);

        if (result.ExitCode != 0)
        {
            Console.Error.WriteLine($"FAIL (exit {result.ExitCode})");

            if (!string.IsNullOrWhiteSpace(result.Stderr))
                Console.Error.WriteLine(result.Stderr.TrimEnd());

            return 1;
        }

        Console.WriteLine($"Done: {state} review posted to {fullRepo}#{pr}{inlineNote}");
        return 0;
    }

    private static string Describe(InlineComment c) =>
        c.StartLine is null ? c.Line.ToString() : $"{c.StartLine}-{c.Line}";

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
