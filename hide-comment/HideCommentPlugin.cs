using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.HideComment;

public sealed class HideCommentPlugin : IGavinPlugin
{
    public static readonly IReadOnlyList<string> Classifiers =
        ["ABUSE", "DUPLICATE", "LOW_QUALITY", "OFF_TOPIC", "OUTDATED", "RESOLVED", "SPAM"];

    public const string DefaultClassifier = "OUTDATED";

    public string Command => "hide-comment";

    public string Description => "Hide your own GitHub PR reviews and comments as outdated (collapsed, not deleted)";

    public string HelpText => """
        Usage:
          gavin hide-comment url=<review, comment or inline comment url>
          gavin hide-comment url=<pr url> url=<pr url> --all-mine --reviews-only --keep-latest
          gavin hide-comment url=<pr url> --all-mine
          gavin hide-comment url=<pr url> --all-mine --dry-run
          gavin hide-comment url=<url> --reason=resolved
          gavin hide-comment url=<url> --unhide

        url           The browser url. With a fragment it names exactly one item:
                        #pullrequestreview-<id>   a submitted review
                        #discussion_r<id>         an inline review comment
                        #issuecomment-<id>        a conversation comment
                      Without one it names a pull request, and --all-mine is then required.
        --all-mine    Every item of yours on the pull request: reviews, inline comments and
                      conversation comments. Items already in the requested state are skipped.
        url=          Repeatable. One run can sweep many pull requests, all under the same flags. A
                      pull request that fails is reported and the sweep carries on.
        urls-file=    A text file of urls, one per line, added to any url= given.
        --reviews-only  With --all-mine, only submitted reviews, not inline or conversation comments.
        --keep-latest   With --all-mine, leave your most recent matching item visible (by creation
                        time, counting hidden ones), so only the older ones are hidden.
        --reason=     OUTDATED (default), RESOLVED, DUPLICATE, LOW_QUALITY, OFF_TOPIC, ABUSE or SPAM.
                      Any casing. This is the label GitHub shows on the collapsed item.
        --unhide      Expand the item again instead of collapsing it. --reason is not used.
        --dry-run     Print what would be changed, writing nothing.

        Only the signed-in gh user's own items are touched. An item written by someone else is
        refused with nothing written, and there is no override.

        A hidden item is collapsed under a "Hide" label, and stays on the pull request and in
        the API. A review's verdict (approve or request changes) is not withdrawn by hiding it.

        Each change is confirmed from the response, which must say the item is now hidden (or
        shown, under --unhide). A pull request with more than 100 conversation comments, reviews
        or review threads, or more than 100 comments in one thread, is refused whole rather than
        half-hidden.

        Examples:
          gavin hide-comment url=https://github.com/StoreFeeder/sfclassic-service/pull/1501 --all-mine --dry-run
          gavin hide-comment url=https://github.com/StoreFeeder/sfclassic-service/pull/1501#pullrequestreview-3456789012
          gavin hide-comment url=https://github.com/StoreFeeder/sfclassic/pull/9197#issuecomment-4567890123 --unhide
        """;

    private readonly IGitHubRunner _gh;

    public HideCommentPlugin() : this(new GhCliRunner())
    {
    }

    public HideCommentPlugin(IGitHubRunner gh)
    {
        _gh = gh;
    }

    public async Task<int> RunAsync(string[] args)
    {
        var urls = new List<string>();
        var classifier = DefaultClassifier;
        var allMine = false;
        var reviewsOnly = false;
        var keepLatest = false;
        var unhide = false;
        var dryRun = false;

        foreach (var arg in args)
        {
            if (arg.StartsWith("url=", StringComparison.OrdinalIgnoreCase))
            {
                urls.Add(arg[4..]);
            }
            else if (arg.StartsWith("urls-file=", StringComparison.OrdinalIgnoreCase))
            {
                var path = arg[10..];
                if (!File.Exists(path))
                {
                    return Fail($"No such file: {path}");
                }

                urls.AddRange(File.ReadAllLines(path).Select(line => line.Trim()).Where(line => line.Length > 0));
            }
            else if (arg.Equals("--reviews-only", StringComparison.OrdinalIgnoreCase))
            {
                reviewsOnly = true;
            }
            else if (arg.Equals("--keep-latest", StringComparison.OrdinalIgnoreCase))
            {
                keepLatest = true;
            }
            else if (arg.StartsWith("--reason=", StringComparison.OrdinalIgnoreCase))
            {
                classifier = arg[9..].Trim().ToUpperInvariant().Replace('-', '_');
                if (!Classifiers.Contains(classifier))
                {
                    return Fail($"Unknown --reason '{arg[9..]}'. One of: {string.Join(", ", Classifiers)}.");
                }
            }
            else if (arg.Equals("--all-mine", StringComparison.OrdinalIgnoreCase))
            {
                allMine = true;
            }
            else if (arg.Equals("--unhide", StringComparison.OrdinalIgnoreCase))
            {
                unhide = true;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return Fail($"Unrecognised argument '{arg}'.");
            }
        }

        if (urls.Count == 0)
        {
            return Fail("Missing required argument. Need: url=<review, comment or pull request url>, repeatable");
        }

        if ((reviewsOnly || keepLatest) && !allMine)
        {
            return Fail("--reviews-only and --keep-latest narrow --all-mine, so they need it.");
        }

        if (keepLatest && unhide)
        {
            return Fail("--keep-latest has no meaning under --unhide.");
        }

        var targets = new List<PullRequestTarget>();

        foreach (var url in urls)
        {
            var parse = PullRequestTargetParser.Parse(url);
            if (!parse.IsRecognised)
            {
                return Fail(parse.Message);
            }

            var target = parse.Target!;

            if (target.NamesOneItem && allMine)
            {
                return Fail($"{url} names one item and --all-mine names all of them. Drop one.");
            }

            if (!target.NamesOneItem && !allMine)
            {
                return Fail($"{url} is a bare pull request url, which needs --all-mine. To hide one item, paste its own url, the one with #pullrequestreview-, #discussion_r or #issuecomment- on the end.");
            }

            targets.Add(target);
        }

        var rules = new SelectionRules(unhide, reviewsOnly, keepLatest);
        var failedPullRequests = 0;

        foreach (var target in targets)
        {
            if (await ProcessAsync(target, rules, classifier, dryRun) != 0)
            {
                failedPullRequests++;
            }
        }

        if (targets.Count > 1)
        {
            Console.WriteLine($"Summary: {targets.Count - failedPullRequests} of {targets.Count} pull requests clean, {failedPullRequests} failed.");
        }

        return failedPullRequests > 0 ? 1 : 0;
    }

    private async Task<int> ProcessAsync(PullRequestTarget target, SelectionRules rules, string classifier, bool dryRun)
    {
        var unhide = rules.Unhide;
        var inventoryRead = await ReadInventoryAsync(target);
        if (!inventoryRead.IsSuccess)
        {
            return Fail($"{target.Describe()}: {inventoryRead.Message}");
        }

        var inventory = inventoryRead.Inventory!;
        var selection = Select(inventory, target, rules);

        if (!selection.IsSuccess)
        {
            return Fail(selection.Message);
        }

        var verb = unhide ? "Showing" : $"Hiding as {classifier}";
        Console.WriteLine($"{verb} on {target.Describe()} as {inventory.ViewerLogin}");

        if (selection.Comments.Count == 0)
        {
            Console.WriteLine($"Done: nothing to change, {selection.Message}");
            return 0;
        }

        foreach (var comment in selection.Comments)
        {
            Console.WriteLine($"  {(dryRun ? "would change" : "change")}: {comment.Describe()}");
        }

        if (dryRun)
        {
            Console.WriteLine("Done: dry run, nothing was sent.");
            return 0;
        }

        var failures = 0;

        foreach (var comment in selection.Comments)
        {
            var outcome = await ChangeAsync(comment, unhide, classifier);

            if (outcome.IsConfirmed)
            {
                Console.WriteLine($"  confirmed: {comment.Url} is now {(unhide ? "shown" : "hidden")}");
            }
            else
            {
                failures++;
                Console.Error.WriteLine($"  NOT confirmed: {comment.Url}: {outcome.Message}");
            }
        }

        if (failures > 0)
        {
            Console.Error.WriteLine($"FAIL: {failures} of {selection.Comments.Count} could not be changed.");
            return 1;
        }

        Console.WriteLine($"Done: {(unhide ? "showed" : "hid")} {selection.Comments.Count}.");
        return 0;
    }

    public static CommentSelection Select(CommentInventory inventory, PullRequestTarget target, SelectionRules rules)
    {
        var unhide = rules.Unhide;

        if (!target.NamesOneItem)
        {
            var mine = inventory.Comments
                .Where(comment => comment.IsWrittenBy(inventory.ViewerLogin))
                .Where(comment => !rules.ReviewsOnly || comment.Kind == CommentKind.Review)
                .ToList();

            var latest = rules.KeepLatest ? mine.MaxBy(comment => comment.CreatedAt) : null;
            var needing = mine.Where(comment => comment != latest && comment.IsMinimized == unhide).ToList();
            return CommentSelection.Chosen(needing, $"{mine.Count} of your matching items, none needing a change.");
        }

        var matches = inventory.Comments.Where(comment => comment.EndsWithFragment(target.Fragment)).ToList();

        if (matches.Count != 1)
        {
            return CommentSelection.Refused($"Found {matches.Count} items on {target.Describe()} whose url ends {target.Fragment}. Expected exactly one.");
        }

        var item = matches[0];

        if (!item.IsWrittenBy(inventory.ViewerLogin))
        {
            return CommentSelection.Refused($"{item.Url} was written by '{item.AuthorLogin}', not by you ({inventory.ViewerLogin}). Only your own items are touched.");
        }

        return item.IsMinimized == unhide
            ? CommentSelection.Chosen([item], "")
            : CommentSelection.Chosen([], $"{item.Url} is already {(unhide ? "shown" : "hidden")}.");
    }

    public static string BuildHideRequestJson(string nodeId, string classifier)
    {
        const string mutation = """
            mutation($id: ID!, $classifier: ReportedContentClassifiers!) {
              minimizeComment(input: { subjectId: $id, classifier: $classifier }) {
                minimizedComment { isMinimized }
              }
            }
            """;

        return JsonSerializer.Serialize(new { query = mutation, variables = new { id = nodeId, classifier } });
    }

    public static string BuildUnhideRequestJson(string nodeId)
    {
        const string mutation = """
            mutation($id: ID!) {
              unminimizeComment(input: { subjectId: $id }) {
                unminimizedComment { isMinimized }
              }
            }
            """;

        return JsonSerializer.Serialize(new { query = mutation, variables = new { id = nodeId } });
    }

    public static ChangeOutcome ReadOutcome(string json, bool unhide)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return ChangeOutcome.Rejected("GitHub returned something that is not json.");
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("errors", out var errors))
            {
                return ChangeOutcome.Rejected(errors.GetRawText());
            }

            var mutationName = unhide ? "unminimizeComment" : "minimizeComment";
            var resultName = unhide ? "unminimizedComment" : "minimizedComment";

            if (!root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty(mutationName, out var mutation)
                || mutation.ValueKind != JsonValueKind.Object
                || !mutation.TryGetProperty(resultName, out var result)
                || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("isMinimized", out var isMinimized))
            {
                return ChangeOutcome.Rejected("The response did not say whether the item changed.");
            }

            var nowMinimized = isMinimized.GetBoolean();

            return nowMinimized == !unhide
                ? ChangeOutcome.Confirmed
                : ChangeOutcome.Rejected($"GitHub answered but the item is still {(nowMinimized ? "hidden" : "shown")}.");
        }
    }

    private async Task<CommentInventoryRead> ReadInventoryAsync(PullRequestTarget target)
    {
        var result = await _gh.GraphQlAsync(CommentInventoryQuery.BuildRequestJson(target));

        if (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.Stdout))
        {
            return CommentInventoryRead.Failed($"Could not read {target.Describe()}: {result.Stderr.Trim()}");
        }

        return CommentInventoryParser.Parse(result.Stdout);
    }

    private async Task<ChangeOutcome> ChangeAsync(PullRequestComment comment, bool unhide, string classifier)
    {
        var request = unhide
            ? BuildUnhideRequestJson(comment.NodeId)
            : BuildHideRequestJson(comment.NodeId, classifier);

        var result = await _gh.GraphQlAsync(request);

        if (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.Stdout))
        {
            return ChangeOutcome.Rejected(result.Stderr.Trim());
        }

        return ReadOutcome(result.Stdout, unhide);
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}

public sealed record SelectionRules(bool Unhide, bool ReviewsOnly, bool KeepLatest);

public sealed record CommentSelection(IReadOnlyList<PullRequestComment> Comments, bool IsSuccess, string Message)
{
    public static CommentSelection Chosen(IReadOnlyList<PullRequestComment> comments, string whenEmpty) =>
        new(comments, true, whenEmpty);

    public static CommentSelection Refused(string message) => new([], false, message);
}

public sealed record ChangeOutcome(bool IsConfirmed, string Message)
{
    public static readonly ChangeOutcome Confirmed = new(true, "confirmed");

    public static ChangeOutcome Rejected(string message) => new(false, message);
}
