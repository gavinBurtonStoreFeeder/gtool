using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.AttachFile;

public enum AttachOutcomeKind
{
    Uploaded,
    AlreadyAttached,
    WouldUpload,
    Failed,
}

public sealed record AttachOutcome(string FileName, AttachOutcomeKind Kind, long Size = 0, string Message = "");

public sealed record ExistingAttachment(string Name, long Size);

public sealed class AttachFilePlugin : IGavinPlugin
{
    public string Command => "attach-file";
    public string Description => "Attach files to an Azure DevOps work item";

    public string HelpText => """
        Usage:
          gavin attach-file <work-item-id> <path> [<path>...] [--comment=<text>] [--force] [--dry-run]

        Options:
          --comment=<text>  Comment recorded against every attachment in this run.
          --force           Upload even when a file of the same name and size is already attached.
          --dry-run         Report what would be uploaded and write nothing.

        The work item id may be given as 124117, #124117, AB#124117 or a work item URL,
        with or without a trailing slash or query string.

        A file whose name and byte size already match an attachment on the work item is
        skipped, so a retried run does not leave two copies behind. ADO happily accepts
        duplicate attachments with the same name, and nothing downstream can tell them
        apart, so the guard is here rather than left to the caller. --force overrides it
        for the case where the content genuinely changed but the size did not.

        Every upload is confirmed by re-reading the work item's relations afterwards,
        because a 200 from the patch is not proof the relation is on the item.

        Attaching is two operations against ADO: the bytes are posted to the attachments
        API, which returns a url, and that url is then added to the work item's relations
        as an AttachedFile. An upload with no relation added leaves an orphan blob that
        no work item references, so the relation failing is reported as a failure of the
        whole file rather than a partial success.

        Examples:
          gavin attach-file 124117 C:/tmp/error-log.json
          gavin attach-file AB#124117 a.json b.png --comment="Live log for 5de71ce9"
          gavin attach-file 124117 C:/tmp/error-log.json --dry-run
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string AzureDevOpsResourceId = "499b84ac-1321-427f-aa17-267ca6975798";
    private const string AttachedFileRel = "AttachedFile";

    private readonly IAzRunner _az;
    private readonly IAdoHttp _http;

    public AttachFilePlugin() : this(new AzCliRunner(), new AdoHttpClient())
    {
    }

    public AttachFilePlugin(IAzRunner az, IAdoHttp http)
    {
        _az = az;
        _http = http;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? workItemId = null;
        var paths = new List<string>();
        string? comment = null;
        var force = false;
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var (name, inlineValue) = SplitFlag(arg);

            switch (name.ToLowerInvariant())
            {
                case "--comment":
                    comment = inlineValue ?? Next(args, ref i);
                    if (comment is null)
                        return Error("--comment needs some text.");
                    break;

                case "--force":
                    force = true;
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "help":
                case "--help":
                case "-h":
                    Console.WriteLine(HelpText);
                    return 0;

                default:
                    if (arg.StartsWith('-'))
                        return Error($"Unknown option: '{arg}'");

                    if (workItemId is null)
                    {
                        var candidate = NormaliseId(arg);
                        if (!IsWorkItemId(candidate))
                            return Error($"Not a work item id: '{arg}'");
                        workItemId = candidate;
                    }
                    else if (!paths.Contains(arg))
                    {
                        paths.Add(arg);
                    }

                    break;
            }
        }

        if (workItemId is null)
            return Error("Usage: gavin attach-file <work-item-id> <path> [<path>...]");

        if (paths.Count == 0)
            return Error("No file given. Pass at least one path.");

        var missing = paths.Where(path => !File.Exists(path)).ToList();
        if (missing.Count > 0)
            return Error($"File not found: {string.Join(", ", missing)}");

        var outcomes = await ApplyAsync(workItemId, paths, comment, force, dryRun);

        foreach (var outcome in outcomes)
            Write(outcome, workItemId);

        return outcomes.Any(outcome => outcome.Kind == AttachOutcomeKind.Failed) ? 1 : 0;
    }

    public async Task<List<AttachOutcome>> ApplyAsync(string workItemId, IEnumerable<string> paths, string? comment, bool force, bool dryRun)
    {
        var outcomes = new List<AttachOutcome>();
        var pathList = paths.ToList();

        var workItemJson = await ReadWorkItemAsync(workItemId);
        if (workItemJson is null)
        {
            foreach (var path in pathList)
                outcomes.Add(new AttachOutcome(Path.GetFileName(path), AttachOutcomeKind.Failed, Message: $"could not read AB#{workItemId}"));
            return outcomes;
        }

        var title = ParseTitle(workItemJson);
        if (!string.IsNullOrWhiteSpace(title))
            Console.WriteLine($"AB#{workItemId} | {title}");

        var existing = ParseExistingAttachments(workItemJson);

        string? token = null;
        var tokenFetched = false;

        foreach (var path in pathList)
        {
            var fileName = Path.GetFileName(path);

            byte[] content;
            try
            {
                content = await File.ReadAllBytesAsync(path);
            }
            catch (IOException ex)
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Failed, Message: $"could not read the file: {ex.Message}"));
                continue;
            }

            if (!force && IsAlreadyAttached(existing, fileName, content.Length))
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.AlreadyAttached, content.Length));
                continue;
            }

            if (dryRun)
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.WouldUpload, content.Length));
                continue;
            }

            if (!tokenFetched)
            {
                token = await GetAccessTokenAsync();
                tokenFetched = true;
            }

            if (token is null)
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Failed, content.Length,
                    "could not get an Azure DevOps access token from az"));
                continue;
            }

            var upload = await _http.UploadAttachmentAsync(Org, fileName, content, token);
            if (!upload.Ok)
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Failed, content.Length, upload.Error));
                continue;
            }

            var relation = await _http.AddAttachedFileRelationAsync(Org, workItemId, upload.AttachmentUrl, comment, token);
            if (!relation.Ok)
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Failed, content.Length,
                    $"the file uploaded but was not linked to AB#{workItemId}, so the blob is orphaned: {relation.Error}"));
                continue;
            }

            var confirmedJson = await ReadWorkItemAsync(workItemId);
            var confirmed = confirmedJson is null ? [] : ParseExistingAttachments(confirmedJson);
            if (!IsAlreadyAttached(confirmed, fileName, content.Length))
            {
                outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Failed, content.Length,
                    $"the patch reported success but AB#{workItemId} does not list {fileName}"));
                continue;
            }

            existing = confirmed;
            outcomes.Add(new AttachOutcome(fileName, AttachOutcomeKind.Uploaded, content.Length));
        }

        return outcomes;
    }

    private async Task<string?> ReadWorkItemAsync(string workItemId)
    {
        var result = await _az.RunAsync(
            "boards", "work-item", "show",
            "--id", workItemId,
            "--org", Org,
            "--expand", "relations",
            "--output", "json");

        return result.ExitCode != 0 ? null : result.Stdout;
    }

    private async Task<string?> GetAccessTokenAsync()
    {
        var result = await _az.RunAsync(
            "account", "get-access-token",
            "--resource", AzureDevOpsResourceId,
            "--output", "json");

        return result.ExitCode != 0 ? null : ParseAccessToken(result.Stdout);
    }

    public static bool IsAlreadyAttached(IEnumerable<ExistingAttachment> existing, string fileName, long size) =>
        existing.Any(attachment =>
            string.Equals(attachment.Name, fileName, StringComparison.OrdinalIgnoreCase) &&
            attachment.Size == size);

    public static List<ExistingAttachment> ParseExistingAttachments(string json)
    {
        var attachments = new List<ExistingAttachment>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("relations", out var relations) || relations.ValueKind != JsonValueKind.Array)
                return attachments;

            foreach (var relation in relations.EnumerateArray())
            {
                var rel = relation.TryGetProperty("rel", out var relElement) ? relElement.GetString() : null;
                if (!string.Equals(rel, AttachedFileRel, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!relation.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object)
                    continue;

                var name = attributes.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                if (name.Length == 0)
                    continue;

                var size = attributes.TryGetProperty("resourceSize", out var sizeElement) && sizeElement.ValueKind == JsonValueKind.Number
                    ? sizeElement.GetInt64()
                    : -1;

                attachments.Add(new ExistingAttachment(name, size));
            }
        }
        catch (JsonException)
        {
            return attachments;
        }

        return attachments;
    }

    public static string? ParseAttachmentUrl(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("url", out var url) ? url.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? ParseAccessToken(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("accessToken", out var token) ? token.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string ParseTitle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                return "";

            return fields.TryGetProperty("System.Title", out var title) ? title.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    public static string BuildRelationPatch(string attachmentUrl, string? comment)
    {
        var relation = new Dictionary<string, object>
        {
            ["rel"] = AttachedFileRel,
            ["url"] = attachmentUrl,
        };

        if (!string.IsNullOrWhiteSpace(comment))
            relation["attributes"] = new Dictionary<string, object> { ["comment"] = comment };

        var patch = new[]
        {
            new Dictionary<string, object>
            {
                ["op"] = "add",
                ["path"] = "/relations/-",
                ["value"] = relation,
            },
        };

        return JsonSerializer.Serialize(patch);
    }

    public static (string Name, string? InlineValue) SplitFlag(string arg)
    {
        if (!arg.StartsWith("--"))
            return (arg, null);

        var equals = arg.IndexOf('=');
        return equals < 0 ? (arg, null) : (arg[..equals], arg[(equals + 1)..]);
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

    public static bool IsWorkItemId(string text) =>
        int.TryParse(text, out var id) && id > 0;

    public static string Render(AttachOutcome outcome, string workItemId) => outcome.Kind switch
    {
        AttachOutcomeKind.Uploaded => $"uploaded {outcome.FileName} ({Describe(outcome.Size)}) -> AB#{workItemId}",
        AttachOutcomeKind.AlreadyAttached => $"skip     {outcome.FileName} ({Describe(outcome.Size)}) already attached, pass --force to upload anyway",
        AttachOutcomeKind.WouldUpload => $"would    upload {outcome.FileName} ({Describe(outcome.Size)}) -> AB#{workItemId}",
        _ => $"FAIL     {outcome.FileName}: {outcome.Message}",
    };

    public static string Describe(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.#} KB";

    public static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }

    private static void Write(AttachOutcome outcome, string workItemId)
    {
        var line = Render(outcome, workItemId);
        if (outcome.Kind == AttachOutcomeKind.Failed)
            Console.Error.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    private static string? Next(string[] args, ref int index) =>
        index + 1 < args.Length ? args[++index] : null;

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
