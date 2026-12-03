using System.Text.Json;
using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertWorkItemComment;

public enum OutcomeKind
{
    Created,
    Updated,
    WouldCreate,
    WouldUpdate,
    Failed,
}

public sealed record CommentOutcome(
    string WorkItemId,
    OutcomeKind Kind,
    long CommentId = 0,
    string Type = "",
    string Title = "",
    int Version = 0,
    string Url = "",
    string Message = "");

public sealed record ExistingComment(long Id, int Version, string WorkItemId);

public sealed class UpsertWorkItemCommentPlugin : IGavinPlugin
{
    public string Command => "upsert-work-item-comment";

    public string Description => "Post a comment to an Azure DevOps work item, or correct one already posted";

    public string HelpText => """
        Usage:
          gavin upsert-work-item-comment <work-item-id> body=<path> model=<model> [comment-id=<id>] [--dry-run]

        Arguments:
          <work-item-id>   The work item to comment on. Accepts 124442, #124442, AB#124442
                           or a work item URL, with or without a trailing slash or query string.
          body=<path>      Path to a markdown file holding the comment.
          model=<model>    Required, --dry-run included. The name of the model you are running
                           as, e.g. claude-opus-5-5. It goes into the sign-off. Letters, digits,
                           '.', '-', '_', '/', ':' and spaces, at most 20 characters. Missing or
                           invalid is refused before any call to Azure DevOps.
          comment-id=<id>  Replace the comment with this id instead of adding a new one.
          --dry-run        Print the exact signed HTML that would be sent and write nothing.

        An Azure DevOps comment is stored as HTML, so the body file is markdown and is converted.
        Raw HTML written inside the markdown passes through untouched, so a body that is already
        HTML needs no separate mode.

        The sign-off "- Gavin, via <model>" is appended here, and only when the last non-empty
        line is not already "- Gavin, via <anything>". A body signed with a different model is
        sent as written, with a warning.

        Em dashes are rejected. So is an @mention of an AI agent, before anything is sent.

        comment-id replaces that comment in place. It is accepted only when the comment exists and
        belongs to the work item named, so a copied id cannot reach a different item's history.

        Each write is confirmed against the response: a new comment must come back with an id, and
        a replacement must come back with a version higher than the one it replaced.

        Examples:
          gavin upsert-work-item-comment 124442 body=reply.md model=claude-opus-5-5
          gavin upsert-work-item-comment AB#124442 body=reply.md model=claude-opus-5-5 --dry-run
          gavin upsert-work-item-comment 124442 body=correction.md model=claude-opus-5-5 comment-id=27054693
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string Project = "StoreFeeder Classic";
    private const string ApiVersion = "7.1-preview";

    private readonly IAzRunner _az;

    public UpsertWorkItemCommentPlugin() : this(new AzCliRunner())
    {
    }

    public UpsertWorkItemCommentPlugin(IAzRunner az)
    {
        _az = az;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? workItemId = null;
        string? bodyPath = null;
        string? commentId = null;
        string? modelArg = null;
        var dryRun = false;

        foreach (var arg in args)
        {
            if (arg.Equals("help", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--help", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(HelpText);
                return 0;
            }

            if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
                continue;
            }

            if (TryValue(arg, "body", out var body))
            {
                bodyPath = body;
                continue;
            }

            if (TryValue(arg, "comment-id", out var comment))
            {
                commentId = comment;
                continue;
            }

            if (TryValue(arg, "model", out var modelValue))
            {
                modelArg = modelValue;
                continue;
            }

            if (workItemId is not null)
                return Error($"Unexpected argument: '{arg}'");

            var id = NormaliseId(arg);
            if (!IsPositiveId(id))
                return Error($"Not a work item id: '{arg}'");

            workItemId = id;
        }

        if (workItemId is null)
            return Error("Usage: gavin upsert-work-item-comment <work-item-id> body=<path> model=<model> [comment-id=<id>] [--dry-run]");

        if (string.IsNullOrWhiteSpace(bodyPath))
            return Error("No body given. Add body=<path> naming a markdown file.");

        var model = ModelName.Parse(modelArg);
        if (!model.IsValid)
            return Error(model.Refusal);

        if (commentId is not null && !IsPositiveId(commentId))
            return Error($"Not a comment id: '{commentId}'");

        if (!File.Exists(bodyPath))
            return Error($"Body file not found: {bodyPath}");

        var markdown = await File.ReadAllTextAsync(bodyPath);

        if (string.IsNullOrWhiteSpace(markdown))
            return Error($"{bodyPath} is empty.");

        if (ContainsEmDash(markdown))
            return Error($"{bodyPath} contains an em dash -- replace it and re-run.");

        var signed = Signature.Apply(markdown, model.Model!);
        foreach (var warning in signed.Warnings)
            Console.Error.WriteLine(warning);

        var mentionExit = MentionGuard.BlockIfMentionsFound(signed.Text, $"work item comment on AB#{workItemId}");
        if (mentionExit >= 0)
            return mentionExit;

        var html = MarkdownConverter.ToHtml(EscapeTrailingSignature(signed.Text));

        var outcome = await ApplyAsync(workItemId, html, commentId, dryRun);

        if (dryRun)
            Console.WriteLine(html);

        Write(outcome);

        return outcome.Kind == OutcomeKind.Failed ? 1 : 0;
    }

    public async Task<CommentOutcome> ApplyAsync(string workItemId, string html, string? commentId, bool dryRun)
    {
        var showResult = await _az.RunAsync(
            "boards", "work-item", "show",
            "--id", workItemId, "--org", Org,
            "--output", "json");

        if (showResult.ExitCode != 0)
            return new CommentOutcome(workItemId, OutcomeKind.Failed, Message: FirstLine(showResult.Stderr));

        var item = ParseWorkItem(showResult.Stdout);
        if (item is null)
            return new CommentOutcome(workItemId, OutcomeKind.Failed, Message: "could not read the work item type and title from the az response");

        ExistingComment? existing = null;

        if (commentId is not null)
        {
            var commentResult = await _az.RunAsync(
                "devops", "invoke",
                "--area", "wit",
                "--resource", "comments",
                "--route-parameters", $"project={Project}", $"workItemId={workItemId}", $"commentId={commentId}",
                "--org", Org,
                "--api-version", ApiVersion,
                "--http-method", "GET",
                "--output", "json");

            if (commentResult.ExitCode != 0)
                return new CommentOutcome(workItemId, OutcomeKind.Failed, 0, item.Type, item.Title,
                    Message: $"comment {commentId} could not be read: {FirstLine(commentResult.Stderr)}");

            existing = ParseComment(commentResult.Stdout);
            if (existing is null)
                return new CommentOutcome(workItemId, OutcomeKind.Failed, 0, item.Type, item.Title,
                    Message: $"comment {commentId} could not be read from the az response");

            if (!existing.WorkItemId.Equals(workItemId, StringComparison.Ordinal))
                return new CommentOutcome(workItemId, OutcomeKind.Failed, existing.Id, item.Type, item.Title,
                    Message: $"comment {commentId} belongs to work item {existing.WorkItemId}, not {workItemId}");
        }

        if (dryRun)
            return existing is null
                ? new CommentOutcome(workItemId, OutcomeKind.WouldCreate, 0, item.Type, item.Title)
                : new CommentOutcome(workItemId, OutcomeKind.WouldUpdate, existing.Id, item.Type, item.Title, existing.Version);

        var writeArgs = new List<string>
        {
            "devops", "invoke",
            "--area", "wit",
            "--resource", "comments",
            "--route-parameters", $"project={Project}", $"workItemId={workItemId}",
        };

        if (existing is not null)
            writeArgs.Add($"commentId={existing.Id}");

        writeArgs.AddRange([
            "--org", Org,
            "--api-version", ApiVersion,
            "--http-method", existing is null ? "POST" : "PATCH",
            "--output", "json",
        ]);

        var writeResult = await _az.RunWithBodyAsync(BuildJsonBody(html), [.. writeArgs]);

        if (writeResult.ExitCode != 0)
            return new CommentOutcome(workItemId, OutcomeKind.Failed, existing?.Id ?? 0, item.Type, item.Title,
                Message: FirstLine(writeResult.Stderr));

        var landed = ParseComment(writeResult.Stdout);
        if (landed is null)
            return new CommentOutcome(workItemId, OutcomeKind.Failed, existing?.Id ?? 0, item.Type, item.Title,
                Message: "az reported success but the response carried no comment, so the comment cannot be confirmed");

        if (existing is not null && landed.Version <= existing.Version)
            return new CommentOutcome(workItemId, OutcomeKind.Failed, landed.Id, item.Type, item.Title, landed.Version,
                Message: $"comment {landed.Id} still reports version {landed.Version}, so the replacement did not land");

        var url = UrlFor(workItemId, landed.Id);

        return existing is null
            ? new CommentOutcome(workItemId, OutcomeKind.Created, landed.Id, item.Type, item.Title, landed.Version, url)
            : new CommentOutcome(workItemId, OutcomeKind.Updated, landed.Id, item.Type, item.Title, landed.Version, url);
    }

    public static string BuildJsonBody(string html) =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = html });

    public static bool ContainsEmDash(string text) =>
        EmDashGuard.Contains(text);

    public static string SignAndConvert(string markdown, ModelName model) =>
        MarkdownConverter.ToHtml(EscapeTrailingSignature(Signature.Apply(markdown, model).Text));

    public static string EscapeTrailingSignature(string signedMarkdown)
    {
        var trimmed = signedMarkdown.TrimEnd();
        var lastLineStart = trimmed.LastIndexOf('\n') + 1;
        var lastLine = trimmed[lastLineStart..].Trim();

        if (!lastLine.StartsWith("- ", StringComparison.Ordinal) || !Signature.IsSignatureLine(lastLine))
            return signedMarkdown;

        return string.Concat(trimmed.AsSpan(0, lastLineStart), "\\", lastLine, "\n");
    }

    public static string NormaliseId(string arg)
    {
        var text = arg.Trim();

        var queryStart = text.IndexOfAny(['?', '#']);
        if (queryStart > 0 && text.Contains('/'))
            text = text[..queryStart];

        text = text.TrimEnd('/');

        var lastSlash = text.LastIndexOf('/');
        if (lastSlash >= 0 && lastSlash < text.Length - 1)
            text = text[(lastSlash + 1)..];

        return text.Replace("AB#", "", StringComparison.OrdinalIgnoreCase).TrimStart('#');
    }

    public static bool IsPositiveId(string text) =>
        long.TryParse(text, out var id) && id > 0;

    public sealed record WorkItem(string Type, string Title);

    public static WorkItem? ParseWorkItem(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                return null;

            var type = FieldText(fields, "System.WorkItemType");
            if (string.IsNullOrWhiteSpace(type))
                return null;

            return new WorkItem(type, FieldText(fields, "System.Title"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ExistingComment? ParseComment(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (!root.TryGetProperty("id", out var idElement)
                || idElement.ValueKind != JsonValueKind.Number
                || !idElement.TryGetInt64(out var id)
                || id <= 0)
                return null;

            var version = root.TryGetProperty("version", out var versionElement)
                && versionElement.ValueKind == JsonValueKind.Number
                && versionElement.TryGetInt32(out var parsedVersion)
                    ? parsedVersion
                    : 0;

            var workItemId = root.TryGetProperty("workItemId", out var workItemElement) && workItemElement.ValueKind == JsonValueKind.Number
                ? workItemElement.ToString()
                : "";

            return new ExistingComment(id, version, workItemId);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string UrlFor(string workItemId, long commentId) =>
        $"https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/{workItemId}#{commentId}";

    public static string Render(CommentOutcome outcome) => outcome.Kind switch
    {
        OutcomeKind.Created => $"AB#{outcome.WorkItemId} | {outcome.Type} | comment {outcome.CommentId} added | {outcome.Title}",
        OutcomeKind.Updated => $"AB#{outcome.WorkItemId} | {outcome.Type} | comment {outcome.CommentId} replaced, now version {outcome.Version} | {outcome.Title}",
        OutcomeKind.WouldCreate => $"AB#{outcome.WorkItemId} | {outcome.Type} | would add a comment | {outcome.Title}",
        OutcomeKind.WouldUpdate => $"AB#{outcome.WorkItemId} | {outcome.Type} | would replace comment {outcome.CommentId} | {outcome.Title}",
        _ => $"FAIL AB#{outcome.WorkItemId}: {outcome.Message}",
    };

    private static void Write(CommentOutcome outcome)
    {
        var line = Render(outcome);
        if (outcome.Kind == OutcomeKind.Failed)
        {
            Console.Error.WriteLine(line);
            return;
        }

        Console.WriteLine(line);

        if (outcome.Url.Length > 0)
            Console.WriteLine(outcome.Url);
    }

    private static bool TryValue(string arg, string name, out string value)
    {
        var prefix = $"{name}=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg[prefix.Length..].Trim().Trim('"');
            return true;
        }

        value = "";
        return false;
    }

    private static string FieldText(JsonElement fields, string refName)
    {
        if (!fields.TryGetProperty(refName, out var value))
            return "";

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Object => value.TryGetProperty("displayName", out var displayName)
                ? displayName.GetString() ?? ""
                : value.ToString(),
            _ => "",
        };
    }

    private static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
