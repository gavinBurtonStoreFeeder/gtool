using System.Text.Json;
using Gavin.Lib;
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

public sealed record PiiAnswers(
    string? PiiAffected = null,
    string? DpiaRequired = null,
    string? DpiaDecisionSummary = null)
{
    public static readonly PiiAnswers None = new();

    public bool AnyGiven =>
        PiiAffected is not null || DpiaRequired is not null || DpiaDecisionSummary is not null;
}

public sealed class SetStatePlugin : IGavinPlugin
{
    public string Command => "set-state";
    public string Description => "Move Azure DevOps work items to a state, validated against what that work item type allows";

    public string HelpText => """
        Usage:
          gavin set-state <work-item-id> [<work-item-id>...] --to <state> [options]

        Options:
          --to <state>  The state to move to. Matched case-insensitively, and trimmed,
                        against the states the work item's own type actually allows.
          --pii <yes|no>
                        Personally identifiable information affected.
          --dpia-required <yes|no>
                        Dpia Required. The process demands this once --pii is yes.
          --dpia-summary <text>
                        Dpia decision summary, the justification for the answer. Free
                        text, converted to HTML. For anything longer than a sentence
                        use `gavin upsert-pbi` with dpia-decision-summary.md instead.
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

        The PII answers are written in the SAME patch as the state. The process gates
        the transition itself, so a separate call afterwards is both too late and a
        second revision for nothing. The states that demand an answer are the lists in
        AdoPiiRules, read from the process rather than guessed, and only the work item
        types that actually carry the fields are held to them, so a Feature moving to
        In Progress is unaffected. An answer already on the item is not rewritten.

        An item already in the target state is reported and left alone, so no pointless
        revision is added to its history.

        Ids may be given as 120533, #120533, AB#120533 or a work item URL, with or
        without a trailing slash or query string.

        Examples:
          gavin set-state 120533 --to "Code Review"
          gavin set-state 120533 --to "Code Review" --pii no
          gavin set-state 120533 --to "Code Review" --pii yes --dpia-required yes --dpia-summary "Stores customer email on the order."
          gavin set-state 120536 120540 120541 --to "code review" --pii no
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
        string? pii = null;
        string? dpiaRequired = null;
        string? dpiaSummary = null;
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var (flag, inlineValue) = SplitFlag(args[i]);

            switch (flag)
            {
                case "--to":
                case "--state":
                    if (!TakeValue(args, ref i, inlineValue, out requestedState))
                        return Error("--to needs a state name.");
                    break;
                case "--pii":
                    if (!TakeValue(args, ref i, inlineValue, out pii))
                        return Error($"--pii needs a value. Valid: {AdoFields.ValueList(AdoFields.Pbi.PiiAffected)}");
                    break;
                case "--dpia-required":
                    if (!TakeValue(args, ref i, inlineValue, out dpiaRequired))
                        return Error($"--dpia-required needs a value. Valid: {AdoFields.ValueList(AdoFields.Pbi.DpiaRequired)}");
                    break;
                case "--dpia-summary":
                    if (!TakeValue(args, ref i, inlineValue, out dpiaSummary))
                        return Error("--dpia-summary needs some text.");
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
                    var id = NormaliseId(args[i]);
                    if (!IsWorkItemId(id))
                        return Error($"Not a work item id: '{args[i]}'");
                    workItemIds.Add(id);
                    break;
            }
        }

        if (workItemIds.Count == 0)
            return Error("Usage: gavin set-state <work-item-id> [<work-item-id>...] --to <state> [options]");

        if (string.IsNullOrWhiteSpace(requestedState))
            return Error("No state given. Add --to <state>.");

        var answers = BuildAnswers(pii, dpiaRequired, dpiaSummary, out var answerError);
        if (answers is null)
            return Error(answerError);

        var outcomes = await ApplyAsync(workItemIds, requestedState, dryRun, answers);

        foreach (var outcome in outcomes)
            Write(outcome);

        return outcomes.Any(outcome => outcome.Kind == OutcomeKind.Failed) ? 1 : 0;
    }

    public static PiiAnswers? BuildAnswers(string? pii, string? dpiaRequired, string? dpiaSummary, out string error)
    {
        error = "";
        var problems = new List<string>();

        string? normalisedPii = null;
        if (pii is not null && !AdoFields.TryNormaliseValue(AdoFields.Pbi.PiiAffected, pii, out normalisedPii))
            problems.Add($"--pii '{pii.Trim()}' is not valid. Valid: {AdoFields.ValueList(AdoFields.Pbi.PiiAffected)}");

        string? normalisedDpia = null;
        if (dpiaRequired is not null && !AdoFields.TryNormaliseValue(AdoFields.Pbi.DpiaRequired, dpiaRequired, out normalisedDpia))
            problems.Add($"--dpia-required '{dpiaRequired.Trim()}' is not valid. Valid: {AdoFields.ValueList(AdoFields.Pbi.DpiaRequired)}");

        if (dpiaSummary is not null && string.IsNullOrWhiteSpace(dpiaSummary))
            problems.Add("--dpia-summary is empty.");

        if (dpiaSummary is not null && EmDashGuard.Contains(dpiaSummary))
            problems.Add("--dpia-summary contains an em dash -- replace it.");

        if (problems.Count > 0)
        {
            error = string.Join(Environment.NewLine, problems);
            return null;
        }

        var summaryHtml = dpiaSummary is null
            ? null
            : FieldContent.Convert(dpiaSummary, ExpectedFormat.MarkDown, AdoFields.Pbi.DpiaDecisionSummary.ExpectedFormat);

        return new PiiAnswers(normalisedPii, normalisedDpia, summaryHtml);
    }

    public async Task<List<ItemOutcome>> ApplyAsync(
        IEnumerable<string> workItemIds,
        string requestedState,
        bool dryRun,
        PiiAnswers? answers = null)
    {
        answers ??= PiiAnswers.None;
        var statesByType = new Dictionary<string, List<StateOption>>(StringComparer.OrdinalIgnoreCase);
        var fieldsByType = new Dictionary<string, List<AdoTypeField>>(StringComparer.OrdinalIgnoreCase);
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

            var alreadyThere = item.State.Equals(target.Name, StringComparison.OrdinalIgnoreCase);

            var effectivePii = answers.PiiAffected ?? item.PiiAffected;
            var aPiiRuleCouldBite = answers.AnyGiven
                || AdoPiiRules.RequiresPii(target.Name)
                || AdoPiiRules.RequiresDpia(target.Name, effectivePii);

            var piiCapable = false;
            if (aPiiRuleCouldBite)
            {
                var typeFields = await TypeFieldLookupAsync(item.Type, fieldsByType);
                piiCapable = AdoTypeFieldLookup.Has(typeFields, AdoFields.Pbi.PiiAffected.RefName);
            }

            if (piiCapable)
            {
                var missing = MissingPiiAnswers(target.Name, item, answers);
                if (missing.Count > 0)
                {
                    outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State, target.Name,
                        string.Join(" ", missing)));
                    continue;
                }
            }

            var fieldWrites = piiCapable ? PendingFieldWrites(item, answers) : [];

            if (alreadyThere && fieldWrites.Count == 0)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.AlreadyThere, item.Type, item.Title, item.State, target.Name));
                continue;
            }

            if (dryRun)
            {
                outcomes.Add(new ItemOutcome(
                    workItemId,
                    alreadyThere ? OutcomeKind.AlreadyThere : OutcomeKind.WouldMove,
                    item.Type, item.Title, item.State, target.Name,
                    DescribeWrites(fieldWrites)));
                continue;
            }

            var updateArgs = new List<string>
            {
                "boards", "work-item", "update",
                "--id", workItemId,
                "--org", Org,
                "--output", "json",
            };

            if (!alreadyThere)
            {
                updateArgs.Add("--state");
                updateArgs.Add(target.Name);
            }

            if (fieldWrites.Count > 0)
            {
                updateArgs.Add("--fields");
                foreach (var write in fieldWrites)
                    updateArgs.Add($"{write.Field.RefName}={write.Value}");
            }

            var updateResult = await _az.RunAsync([.. updateArgs]);

            if (updateResult.ExitCode != 0)
            {
                var typeFields = await TypeFieldLookupAsync(item.Type, fieldsByType);
                var azError = WithPiiHint(FirstLine(updateResult.Stderr), typeFields);
                var explanation = ExplainRuleError(azError, item.Type, typeFields);

                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Failed, item.Type, item.Title, item.State, target.Name,
                    explanation.IsEstablished ? $"{azError} {explanation.Text}" : azError));
                continue;
            }

            if (alreadyThere)
            {
                outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.AlreadyThere, item.Type, item.Title, item.State, target.Name,
                    DescribeWrites(fieldWrites)));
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

            outcomes.Add(new ItemOutcome(workItemId, OutcomeKind.Moved, item.Type, item.Title, item.State, landed ?? target.Name,
                DescribeWrites(fieldWrites)));
        }

        return outcomes;
    }

    public sealed record FieldWrite(AdoField Field, string Value);

    public static List<string> MissingPiiAnswers(string targetState, WorkItem item, PiiAnswers answers)
    {
        var missing = new List<string>();

        var pii = answers.PiiAffected ?? item.PiiAffected;
        if (string.IsNullOrWhiteSpace(pii) && AdoPiiRules.RequiresPii(targetState))
            missing.Add($"'{targetState}' needs {AdoFields.Pbi.PiiAffected.Label}: add --pii with {AdoFields.ValueList(AdoFields.Pbi.PiiAffected)}.");

        var dpia = answers.DpiaRequired ?? item.DpiaRequired;
        if (string.IsNullOrWhiteSpace(dpia) && AdoPiiRules.RequiresDpia(targetState, pii))
            missing.Add($"'{targetState}' with PII {AdoPiiRules.PiiAffectedValue} needs {AdoFields.Pbi.DpiaRequired.Label}: add --dpia-required with {AdoFields.ValueList(AdoFields.Pbi.DpiaRequired)}.");

        return missing;
    }

    public static List<FieldWrite> PendingFieldWrites(WorkItem item, PiiAnswers answers)
    {
        var writes = new List<FieldWrite>();

        if (answers.PiiAffected is not null && !answers.PiiAffected.Equals(item.PiiAffected, StringComparison.OrdinalIgnoreCase))
            writes.Add(new FieldWrite(AdoFields.Pbi.PiiAffected, answers.PiiAffected));

        if (answers.DpiaRequired is not null && !answers.DpiaRequired.Equals(item.DpiaRequired, StringComparison.OrdinalIgnoreCase))
            writes.Add(new FieldWrite(AdoFields.Pbi.DpiaRequired, answers.DpiaRequired));

        if (answers.DpiaDecisionSummary is not null)
            writes.Add(new FieldWrite(AdoFields.Pbi.DpiaDecisionSummary, answers.DpiaDecisionSummary));

        return writes;
    }

    private async Task<List<AdoTypeField>> TypeFieldLookupAsync(string type, Dictionary<string, List<AdoTypeField>> cache)
    {
        if (cache.TryGetValue(type, out var known))
            return known;

        var result = await _az.RunAsync(
            "devops", "invoke",
            "--area", "wit",
            "--resource", "workitemtypesfield",
            "--route-parameters", $"project={Project}", $"type={type}",
            "--org", Org,
            "--api-version", "7.1",
            "--output", "json");

        var fields = result.ExitCode == 0 ? AdoTypeFieldLookup.Parse(result.Stdout) : [];
        cache[type] = fields;
        return fields;
    }

    public sealed record RuleError(bool NamesAField, string FieldName)
    {
        public static readonly RuleError NotARuleError = new(false, "");

        public static RuleError Naming(string fieldName) => new(true, fieldName);
    }

    public static RuleError ReadRuleError(string azError)
    {
        const string marker = "Rule Error for field ";

        var start = azError.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return RuleError.NotARuleError;

        var rest = azError[(start + marker.Length)..];

        var end = rest.IndexOf(". Error code", StringComparison.OrdinalIgnoreCase);
        if (end < 0)
            end = rest.IndexOf('.');
        if (end < 0)
            end = rest.Length;

        var name = rest[..end].Trim();
        return name.Length == 0 ? RuleError.NotARuleError : RuleError.Naming(name);
    }

    public sealed record FieldExplanation(bool IsEstablished, string Text)
    {
        public static readonly FieldExplanation NotEstablished = new(false, "");

        public static FieldExplanation Of(string text) => new(true, text);
    }

    public static FieldExplanation ExplainRuleError(string azError, string workItemType, IReadOnlyList<AdoTypeField> typeFields)
    {
        var ruleError = ReadRuleError(azError);
        if (!ruleError.NamesAField)
            return FieldExplanation.NotEstablished;

        var matches = AdoTypeFieldLookup.EveryFieldNamed(typeFields, ruleError.FieldName);
        if (matches.Count == 0)
            return FieldExplanation.NotEstablished;

        if (matches.Count > 1)
            return FieldExplanation.Of(
                $"On a {workItemType}, \"{ruleError.FieldName}\" is the name of {string.Join(" and ", matches.Select(match => match.RefName))}, so the error does not say which.");

        var refName = matches[0].RefName;
        var field = AdoFields.ByRefName(refName, AdoFields.ForWorkItemType(workItemType));

        if (field is null)
            return FieldExplanation.Of($"On a {workItemType}, \"{ruleError.FieldName}\" is {refName}, which gavin has no key for.");

        var labelNote = field.Label.Equals(ruleError.FieldName, StringComparison.OrdinalIgnoreCase)
            ? ""
            : $", labelled {field.Label} on the form";

        return FieldExplanation.Of(
            $"On a {workItemType}, \"{ruleError.FieldName}\" is {refName}: set it with the {field.Key} key{labelNote}.");
    }

    public static string WithPiiHint(string azError, IReadOnlyList<AdoTypeField> typeFields)
    {
        if (!AdoTypeFieldLookup.Has(typeFields, AdoFields.Pbi.PiiAffected.RefName))
            return azError;

        var mentionsPii =
            azError.Contains(AdoFields.Pbi.PiiAffected.RefName, StringComparison.OrdinalIgnoreCase)
            || azError.Contains(AdoFields.Pbi.PiiAffected.Label, StringComparison.OrdinalIgnoreCase)
            || azError.Contains(AdoFields.Pbi.DpiaRequired.RefName, StringComparison.OrdinalIgnoreCase)
            || azError.Contains(AdoFields.Pbi.DpiaRequired.Label, StringComparison.OrdinalIgnoreCase);

        return mentionsPii
            ? $"{azError} Re-run with --pii and, where PII is {AdoPiiRules.PiiAffectedValue}, --dpia-required."
            : azError;
    }

    public static string DescribeWrites(IReadOnlyList<FieldWrite> writes) =>
        writes.Count == 0 ? "" : "set " + string.Join(", ", writes.Select(write => write.Field.Key));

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

    public static (string Flag, string? Value) SplitFlag(string arg)
    {
        if (!arg.StartsWith("--", StringComparison.Ordinal))
            return (arg.ToLowerInvariant(), null);

        var equals = arg.IndexOf('=');
        return equals < 0
            ? (arg.ToLowerInvariant(), null)
            : (arg[..equals].ToLowerInvariant(), arg[(equals + 1)..]);
    }

    private static bool TakeValue(string[] args, ref int index, string? inlineValue, out string? value)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            return inlineValue.Length > 0;
        }

        if (index + 1 >= args.Length)
        {
            value = null;
            return false;
        }

        value = args[++index];
        return true;
    }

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

    public sealed record WorkItem(
        string Type,
        string Title,
        string State,
        string PiiAffected = "",
        string DpiaRequired = "",
        string DpiaDecisionSummary = "");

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
                FieldText(fields, "System.State"),
                FieldText(fields, AdoFields.Pbi.PiiAffected.RefName),
                FieldText(fields, AdoFields.Pbi.DpiaRequired.RefName),
                FieldText(fields, AdoFields.Pbi.DpiaDecisionSummary.RefName));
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
        OutcomeKind.Moved => $"AB#{outcome.WorkItemId} | {outcome.Type} | {outcome.FromState} -> {outcome.ToState} | {outcome.Title}{Suffix(outcome.Message)}",
        OutcomeKind.AlreadyThere => $"AB#{outcome.WorkItemId} | {outcome.Type} | already {outcome.FromState} | {outcome.Title}{Suffix(outcome.Message)}",
        OutcomeKind.WouldMove => $"AB#{outcome.WorkItemId} | {outcome.Type} | would move {outcome.FromState} -> {outcome.ToState} | {outcome.Title}{Suffix(outcome.Message)}",
        _ => $"FAIL AB#{outcome.WorkItemId}: {outcome.Message}",
    };

    private static string Suffix(string message) =>
        string.IsNullOrWhiteSpace(message) ? "" : $" | {message}";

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
