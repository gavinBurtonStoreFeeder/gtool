using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.AddLink;

public enum OutcomeKind
{
    Linked,
    AlreadyLinked,
    Replaced,
    WouldLink,
    WouldReplace,
    Failed,
}

public sealed record LinkOutcome(
    string ChildId,
    OutcomeKind Kind,
    string ChildType = "",
    string ChildTitle = "",
    string DisplacedParentId = "",
    string Message = "");

public sealed record WorkItem(string Id, string Type, string Title, string? ParentId);

public sealed class AddLinkPlugin : IGavinPlugin
{
    public string Command => "add-link";
    public string Description => "Add a child link between Azure DevOps work items";

    public string HelpText => """
        Usage:
          gavin add-link child --parent=<id> --child=<id> [--child=<id>...] [--replace] [--dry-run]

        Options:
          --parent=<id>  The work item that gains a child.
          --child=<id>   The work item that becomes its child. Repeat for several.
          --replace      Re-parent a child that already has a different parent.
          --dry-run      Report what would change and write nothing.

        Both ends are named, so neither is positional and there is no way to get them
        the wrong way round.

        The link type is a subcommand rather than a flag, so other relation types can
        be added later without changing the shape of the command. Only 'child' exists
        today.

        It is 'child' and not 'parent' because a work item can hold exactly one parent.
        Adding a child to a parent is purely additive and never displaces anything,
        whereas setting a parent on an item that has one is a replace wearing an add's
        clothing. That distinction is the whole reason this command is called add-link.

        The one-parent rule is still what bites, from the other direction: a child that
        already belongs to a different parent is refused, naming the parent it has, and
        nothing is written. --replace removes the existing parent link first. Without it
        the refusal is deliberate, because re-parenting silently rearranges someone's
        board hierarchy.

        A child already linked to the requested parent is reported and left alone, so no
        pointless revision is added to either item's history.

        Every link is confirmed by re-reading the child afterwards, because az reporting
        success is not the same as the link being there.

        Ids may be given as 121633, #121633, AB#121633 or a work item URL, with or
        without a trailing slash or query string.

        Examples:
          gavin add-link child --parent=121640 --child=121633
          gavin add-link child --parent=121640 --child=121633 --child=121634
          gavin add-link child --parent=121640 --child=AB#121633 --dry-run
          gavin add-link child --parent=121640 --child=121633 --replace
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string ParentRel = "System.LinkTypes.Hierarchy-Reverse";

    private readonly IAzRunner _az;

    public AddLinkPlugin() : this(new AzCliRunner())
    {
    }

    public AddLinkPlugin(IAzRunner az)
    {
        _az = az;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? linkType = null;
        string? parentId = null;
        var childIds = new List<string>();
        var replace = false;
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var (name, inlineValue) = SplitFlag(arg);

            switch (name.ToLowerInvariant())
            {
                case "--parent":
                    var parentValue = inlineValue ?? Next(args, ref i);
                    if (parentValue is null)
                        return Error("--parent needs a work item id.");
                    parentId = NormaliseId(parentValue);
                    if (!IsWorkItemId(parentId))
                        return Error($"Not a work item id: '{parentValue}'");
                    break;

                case "--child":
                    var childValue = inlineValue ?? Next(args, ref i);
                    if (childValue is null)
                        return Error("--child needs a work item id.");
                    var childId = NormaliseId(childValue);
                    if (!IsWorkItemId(childId))
                        return Error($"Not a work item id: '{childValue}'");
                    if (!childIds.Contains(childId))
                        childIds.Add(childId);
                    break;

                case "--replace":
                    replace = true;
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
                    if (linkType is not null)
                        return Error($"Unexpected argument: '{arg}'. Ids go in --parent and --child.");
                    linkType = arg;
                    break;
            }
        }

        if (linkType is null)
            return Error("Usage: gavin add-link child --parent=<id> --child=<id> [--replace] [--dry-run]");

        if (!linkType.Equals("child", StringComparison.OrdinalIgnoreCase))
            return Error($"'{linkType}' is not a link type this command supports. Only 'child' exists.");

        if (parentId is null)
            return Error("No parent given. Add --parent=<id>.");

        if (childIds.Count == 0)
            return Error("No child given. Add --child=<id>.");

        if (childIds.Contains(parentId))
            return Error($"AB#{parentId} cannot be its own child.");

        var outcomes = await ApplyAsync(parentId, childIds, replace, dryRun);

        foreach (var outcome in outcomes)
            Write(outcome, parentId);

        return outcomes.Any(outcome => outcome.Kind == OutcomeKind.Failed) ? 1 : 0;
    }

    public async Task<List<LinkOutcome>> ApplyAsync(string parentId, IEnumerable<string> childIds, bool replace, bool dryRun)
    {
        var outcomes = new List<LinkOutcome>();

        var parent = await ReadWorkItemAsync(parentId);
        if (parent is null)
        {
            foreach (var childId in childIds)
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, Message: $"could not read parent AB#{parentId}"));
            return outcomes;
        }

        Console.WriteLine($"Parent AB#{parent.Id} | {parent.Type} | {parent.Title}");

        foreach (var childId in childIds)
        {
            var child = await ReadWorkItemAsync(childId);
            if (child is null)
            {
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, Message: $"could not read AB#{childId}"));
                continue;
            }

            if (child.ParentId == parentId)
            {
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.AlreadyLinked, child.Type, child.Title));
                continue;
            }

            var displaced = child.ParentId;
            if (displaced is not null && !replace)
            {
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, child.Type, child.Title, displaced,
                    $"already a child of AB#{displaced}. Pass --replace to move it, or change it by hand."));
                continue;
            }

            if (dryRun)
            {
                outcomes.Add(new LinkOutcome(childId,
                    displaced is null ? OutcomeKind.WouldLink : OutcomeKind.WouldReplace,
                    child.Type, child.Title, displaced ?? ""));
                continue;
            }

            if (displaced is not null)
            {
                var removeResult = await _az.RunAsync(
                    "boards", "work-item", "relation", "remove",
                    "--id", childId,
                    "--relation-type", "parent",
                    "--target-id", displaced,
                    "--yes",
                    "--org", Org,
                    "--output", "json");

                if (removeResult.ExitCode != 0)
                {
                    outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, child.Type, child.Title, displaced,
                        $"could not remove the existing parent AB#{displaced}: {FirstLine(removeResult.Stderr)}"));
                    continue;
                }
            }

            var addResult = await _az.RunAsync(
                "boards", "work-item", "relation", "add",
                "--id", parentId,
                "--relation-type", "child",
                "--target-id", childId,
                "--org", Org,
                "--output", "json");

            if (addResult.ExitCode != 0)
            {
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, child.Type, child.Title, displaced ?? "",
                    FirstLine(addResult.Stderr)));
                continue;
            }

            // az exiting 0 is not proof the link landed, and a removed parent with no
            // replacement is worse than a refusal, so the child is read back.
            var confirmed = await ReadWorkItemAsync(childId);
            if (confirmed is null || confirmed.ParentId != parentId)
            {
                outcomes.Add(new LinkOutcome(childId, OutcomeKind.Failed, child.Type, child.Title, displaced ?? "",
                    $"az reported success but AB#{childId} reports its parent as {Describe(confirmed?.ParentId)}"));
                continue;
            }

            outcomes.Add(new LinkOutcome(childId,
                displaced is null ? OutcomeKind.Linked : OutcomeKind.Replaced,
                child.Type, child.Title, displaced ?? ""));
        }

        return outcomes;
    }

    private async Task<WorkItem?> ReadWorkItemAsync(string workItemId)
    {
        var result = await _az.RunAsync(
            "boards", "work-item", "show",
            "--id", workItemId,
            "--org", Org,
            "--expand", "relations",
            "--output", "json");

        return result.ExitCode != 0 ? null : ParseWorkItem(result.Stdout);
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

    public static WorkItem? ParseWorkItem(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("fields", out var fields))
                return null;

            var type = FieldText(fields, "System.WorkItemType");
            if (string.IsNullOrWhiteSpace(type))
                return null;

            var id = root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number
                ? idElement.ToString()
                : "";

            return new WorkItem(id, type, FieldText(fields, "System.Title"), ParentIdFromRelations(root));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? ParentIdFromRelations(JsonElement root)
    {
        if (!root.TryGetProperty("relations", out var relations) || relations.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var relation in relations.EnumerateArray())
        {
            var rel = relation.TryGetProperty("rel", out var relElement) ? relElement.GetString() : null;
            if (!string.Equals(rel, ParentRel, StringComparison.OrdinalIgnoreCase))
                continue;

            var url = relation.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
            var id = IdFromUrl(url);
            if (id is not null)
                return id;
        }

        return null;
    }

    public static string? IdFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        var trimmed = url.TrimEnd('/');
        var lastSlash = trimmed.LastIndexOf('/');
        if (lastSlash < 0 || lastSlash == trimmed.Length - 1)
            return null;

        var tail = trimmed[(lastSlash + 1)..];
        return IsWorkItemId(tail) ? tail : null;
    }

    public static string Render(LinkOutcome outcome, string parentId) => outcome.Kind switch
    {
        OutcomeKind.Linked => $"AB#{outcome.ChildId} | {outcome.ChildType} | child of AB#{parentId} | {outcome.ChildTitle}",
        OutcomeKind.Replaced => $"AB#{outcome.ChildId} | {outcome.ChildType} | moved from AB#{outcome.DisplacedParentId} to AB#{parentId} | {outcome.ChildTitle}",
        OutcomeKind.AlreadyLinked => $"AB#{outcome.ChildId} | {outcome.ChildType} | already a child of AB#{parentId} | {outcome.ChildTitle}",
        OutcomeKind.WouldLink => $"AB#{outcome.ChildId} | {outcome.ChildType} | would become a child of AB#{parentId} | {outcome.ChildTitle}",
        OutcomeKind.WouldReplace => $"AB#{outcome.ChildId} | {outcome.ChildType} | would move from AB#{outcome.DisplacedParentId} to AB#{parentId} | {outcome.ChildTitle}",
        _ => $"FAIL AB#{outcome.ChildId}: {outcome.Message}",
    };

    private static void Write(LinkOutcome outcome, string parentId)
    {
        var line = Render(outcome, parentId);
        if (outcome.Kind == OutcomeKind.Failed)
            Console.Error.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    private static string Describe(string? parentId) =>
        parentId is null ? "no parent" : $"AB#{parentId}";

    private static string? Next(string[] args, ref int index) =>
        index + 1 < args.Length ? args[++index] : null;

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
