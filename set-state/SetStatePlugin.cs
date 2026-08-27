using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.SetState;

public enum OutcomeKind
{
    Moved,
    AlreadyThere,
    WouldMove,
    Failed,
}

public sealed record ItemOutcome(
    string WorkItemId,
    OutcomeKind Kind,
    string Type = "",
    string Title = "",
    string FromState = "",
    string ToState = "",
    string Message = "");

public sealed record StateOption(string Name, string Category);

public sealed class SetStatePlugin : IGavinPlugin
{
    public string Command => "set-state";
    public string Description => "Move Azure DevOps work items to a state, validated against what that work item type allows";

    public string HelpText => """
        Usage:
          gavin set-state <work-item-id> [<work-item-id>...] --to <state> [--dry-run]

        Options:
          --to <state>  The state to move to. Matched case-insensitively, and trimmed,
                        against the states the work item's own type actually allows.
          --dry-run     Report what would change and write nothing.

        No state list is hard coded. Every name is resolved against the live list for
        that work item's own type, fetched when it is first needed, so a state that
        does not exist for the type is refused with the valid list rather than failing
        inside az. The types do not share a state set: a Bug has sixteen, a Product
        Backlog Item has the same sixteen in a different order, and a Feature has only
        six, with no Code Review, Test Planning, Testing or Ready For Live at all.

        Case-insensitive matching is not a convenience. The process itself is
        inconsistent: "Ready for Development" and "Ready for Testing" use a lowercase
        "for" while "Ready For Regression" and "Ready For Live" use a capital "For".
        Typing the natural casing is rejected by az but accepted here.

        An item already in the target state is reported and left alone, so no pointless
        revision is added to its history.

        Ids may be given as 120533, #120533, AB#120533 or a work item URL, with or
        without a trailing slash or query string.

        Examples:
          gavin set-state 120533 --to "Code Review"
          gavin set-state 120536 120540 120541 --to "code review"
          gavin set-state 120532 --to "Test Planning" --dry-run
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string Project = "StoreFeeder Classic";

    private readonly IAzRunner _az;

    public SetStatePlugin() : this(new AzCliRunner())
    {
    }

    public SetStatePlugin(IAzRunner az)
    {
        _az = az;
    }

    public async Task<int> RunAsync(string[] args)
    {
        var workItemIds = new List<string>();
        string? requestedState = null;
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--to":
                case "--state":
                    if (i + 1 >= args.Length)
                        return Error("--to needs a state name.");
                    requestedState = args[++i];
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
                    var id = NormaliseId(arg);
                    if (!IsWorkItemId(id))
                        return Error($"Not a work item id: '{arg}'");
                    workItemIds.Add(id);
                    break;
            }
        }

        if (workItemIds.Count == 0)
            return Error("Usage: gavin set-state <work-item-id> [<work-item-id>...] --to <state> [--dry-run]");

        if (string.IsNullOrWhiteSpace(requestedState))
            return Error("No state given. Add --to <state>.");

        var outcomes = await ApplyAsync(workItemIds, requestedState, dryRun);

        foreach (var outcome in outcomes)
            Write(outcome);

        return outcomes.Any(outcome => outcome.Kind == OutcomeKind.Failed) ? 1 : 0;
    }

    public async Task<List<ItemOutcome>> ApplyAsync(IEnumerable<string> workItemIds, string requestedState, bool dryRun)
    {
        var statesByType = new Dictionary<string, List<StateOption>>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new List<ItemOutcome>();

        foreach (var workItemId in workItemIds)
        {
            var showResult = await _az.RunAsync(
                "boards", "work-item", "show",
                "--id", workItemId, "--org", Org,
                "--output", "json");

            if (showResult.ExitCode != 0)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, Message: FirstLine(showResult.Stderr)));
                continue;
            }

            var item = ParseWorkItem(showResult.Stdout);
            if (item is null)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, Message: "could not read the work item type and state from the az response"));
                continue;
            }

            if (!statesByType.TryGetValue(item.Type, out var allowed))
            {
                var statesResult = await _az.RunAsync(
                    "devops", "invoke",
                    "--area", "wit",
                    "--resource", "workitemtypestates",
                    "--route-parameters", $"project={Project}", $"type={item.Type}",
                    "--org", Org,
                    "--api-version", "7.1",
                    "--output", "json");

                var fetched = statesResult.ExitCode == 0 ? ParseStates(statesResult.Stdout) : null;
                if (fetched is null)
                {
                    outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State,
                        Message: $"could not read the states a {item.Type} allows"));
                    continue;
                }

                allowed = fetched;
                statesByType[item.Type] = allowed;
            }

            var target = ResolveState(requestedState, allowed);
            if (target is null)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State,
                    Message: $"'{requestedState.Trim()}' is not a state a {item.Type} can be in. Valid: {string.Join(", ", allowed.Select(state => state.Name))}"));
                continue;
            }

            if (item.State.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.AlreadyThere, item.Type, item.Title, item.State, target.Name));
                continue;
            }

            if (dryRun)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.WouldMove, item.Type, item.Title, item.State, target.Name));
                continue;
            }

            var updateResult = await _az.RunAsync(
                "boards", "work-item", "update",
                "--id", workItemId,
                "--state", target.Name,
                "--org", Org,
                "--output", "json");

            if (updateResult.ExitCode != 0)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State, target.Name,
                    FirstLine(updateResult.Stderr)));
                continue;
            }

            // Trust the state the response carries over the one that was asked for.
            var landed = StateFromResponse(updateResult.Stdout);
            if (landed is not null && !landed.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State, landed,
                    $"asked for '{target.Name}' but the work item reports '{landed}'"));
                continue;
            }

            outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Moved, item.Type, item.Title, item.State, landed ?? target.Name));
        }

        return outcomes;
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

    public static StateOption? ResolveState(string requested, IReadOnlyList<StateOption> allowed)
    {
        var wanted = requested.Trim();
        return allowed.FirstOrDefault(state => state.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
    }

    public static List<StateOption>? ParseStates(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                return null;

            var states = new List<StateOption>();
            foreach (var element in value.EnumerateArray())
            {
                var name = element.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var category = element.TryGetProperty("category", out var categoryElement)
                    ? categoryElement.GetString() ?? ""
                    : "";

                states.Add(new StateOption(name, category));
            }

            return states.Count > 0 ? states : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public sealed record WorkItem(string Type, string Title, string State);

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

            return new WorkItem(
                type,
                FieldText(fields, "System.Title"),
                FieldText(fields, "System.State"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? StateFromResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                return null;

            var state = FieldText(fields, "System.State");
            return string.IsNullOrWhiteSpace(state) ? null : state;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Render(ItemOutcome outcome) => outcome.Kind switch
    {
        OutcomeKind.Moved => $"AB#{outcome.WorkItemId} | {outcome.Type} | {outcome.FromState} -> {outcome.ToState} | {outcome.Title}",
        OutcomeKind.AlreadyThere => $"AB#{outcome.WorkItemId} | {outcome.Type} | already {outcome.FromState} | {outcome.Title}",
        OutcomeKind.WouldMove => $"AB#{outcome.WorkItemId} | {outcome.Type} | would move {outcome.FromState} -> {outcome.ToState} | {outcome.Title}",
        _ => $"FAIL AB#{outcome.WorkItemId}: {outcome.Message}",
    };

    private static void Write(ItemOutcome outcome)
    {
        var line = Render(outcome);
        if (outcome.Kind == OutcomeKind.Failed)
            Console.Error.WriteLine(line);
        else
            Console.WriteLine(line);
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
