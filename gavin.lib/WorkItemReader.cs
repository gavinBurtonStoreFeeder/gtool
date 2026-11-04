using System.Text;
using System.Text.Json;

namespace Gavin.Lib;

public enum ReadRequestKind
{
    Read,
    ShowHelp,
    Rejected,
}

public sealed record WorkItemReadRequest(
    ReadRequestKind Kind,
    string Rejection,
    IReadOnlyList<string> WorkItemIds,
    AdoField? RequestedField,
    bool ListFields,
    bool RawJson)
{
    public static readonly WorkItemReadRequest HelpWanted =
        new(ReadRequestKind.ShowHelp, "", [], null, false, false);

    public static WorkItemReadRequest Rejecting(string rejection) =>
        new(ReadRequestKind.Rejected, rejection, [], null, false, false);

    public static WorkItemReadRequest Reading(
        IReadOnlyList<string> workItemIds,
        AdoField? requestedField,
        bool listFields,
        bool rawJson) =>
        new(ReadRequestKind.Read, "", workItemIds, requestedField, listFields, rawJson);
}

public sealed class WorkItemReader(AzRunner runAz, string org, IReadOnlyList<AdoField> fields, string command)
{
    public WorkItemReadRequest ParseArguments(string[] args)
    {
        var workItemIds = new List<string>();
        string? singleField = null;
        var listFields = false;
        var rawJson = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--field":
                    if (i + 1 >= args.Length)
                        return WorkItemReadRequest.Rejecting($"--field needs a field key. One of: {AdoFields.KeyList(fields)}");
                    singleField = args[++i];
                    break;
                case "--list-fields":
                    listFields = true;
                    break;
                case "--json":
                    rawJson = true;
                    break;
                case "help":
                case "--help":
                case "-h":
                    return WorkItemReadRequest.HelpWanted;
                default:
                    var id = NormaliseId(arg);
                    if (!int.TryParse(id, out _))
                        return WorkItemReadRequest.Rejecting($"Not a work item id: '{arg}'");
                    workItemIds.Add(id);
                    break;
            }
        }

        if (workItemIds.Count == 0)
            return WorkItemReadRequest.Rejecting(
                $"Usage: gavin {command} <work-item-id> [<work-item-id>...] [--field <key>] [--list-fields] [--json]");

        AdoField? requestedField = null;
        if (singleField is not null)
        {
            requestedField = AdoFields.Resolve(singleField, fields);
            if (requestedField is null)
                return WorkItemReadRequest.Rejecting($"Unknown field '{singleField}'. One of: {AdoFields.KeyList(fields)}");
        }

        return WorkItemReadRequest.Reading(workItemIds, requestedField, listFields, rawJson);
    }

    public static string NormaliseId(string arg) =>
        arg.Trim().TrimStart('#').Replace("AB#", "", StringComparison.OrdinalIgnoreCase);

    public async Task<int> RunAsync(string[] args, string helpText)
    {
        var request = ParseArguments(args);

        switch (request.Kind)
        {
            case ReadRequestKind.ShowHelp:
                Console.WriteLine(helpText);
                return 0;
            case ReadRequestKind.Rejected:
                Console.Error.WriteLine(request.Rejection);
                return 1;
        }

        var failures = 0;

        foreach (var workItemId in request.WorkItemIds)
        {
            var (exitCode, stdout, stderr) = await runAz(
                "boards", "work-item", "show",
                "--id", workItemId, "--org", org,
                "--output", "json");

            if (exitCode != 0)
            {
                Console.Error.WriteLine($"FAIL AB#{workItemId}: {FirstLine(stderr)}");
                failures++;
                continue;
            }

            if (request.RawJson)
            {
                Console.WriteLine(stdout);
                continue;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(stdout);
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine($"FAIL AB#{workItemId}: could not parse az output ({ex.Message})");
                failures++;
                continue;
            }

            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("fields", out var values))
                {
                    Console.Error.WriteLine($"FAIL AB#{workItemId}: no fields in response");
                    failures++;
                    continue;
                }

                if (request.ListFields)
                {
                    Console.WriteLine(RenderFieldList(workItemId, fields, values));
                    continue;
                }

                if (request.RequestedField is not null)
                {
                    Console.WriteLine(RenderField(workItemId, request.RequestedField, values));
                    continue;
                }

                Console.WriteLine(RenderSummary(workItemId, doc.RootElement, values));
            }
        }

        return failures > 0 ? 1 : 0;
    }

    public static string RenderFieldList(string workItemId, IReadOnlyList<AdoField> fields, JsonElement values)
    {
        var text = new StringBuilder();
        text.AppendLine($"AB#{workItemId} addressable fields:");

        foreach (var field in fields)
        {
            var isSet = !string.IsNullOrWhiteSpace(FieldText(values, field.RefName));
            text.AppendLine($"  {field.Key} -> {field.Label} [{field.RefName}] {(isSet ? "set" : "not set")}");
            if (field.Warning is not null)
                text.AppendLine($"    NOTE: {field.Warning}");
        }

        return text.ToString().TrimEnd();
    }

    public static string RenderField(string workItemId, AdoField field, JsonElement values)
    {
        var text = new StringBuilder();
        text.AppendLine($"--- AB#{workItemId} {field.Label} (key: {field.Key}, ADO ref: {field.RefName})");

        if (field.Warning is not null)
            text.AppendLine($"    NOTE: {field.Warning}");

        var value = FieldText(values, field.RefName);
        text.Append(string.IsNullOrWhiteSpace(value) ? "    (not set)" : value);

        return text.ToString();
    }

    public static string RenderSummary(string workItemId, JsonElement root, JsonElement values)
    {
        var type = FieldText(values, "System.WorkItemType");
        var title = FieldText(values, "System.Title");
        var state = FieldText(values, "System.State");
        var reason = FieldText(values, "System.Reason");
        var blocked = FieldText(values, "Microsoft.VSTS.CMMI.Blocked");
        var assignedTo = FieldText(values, "System.AssignedTo");
        var iteration = FieldText(values, "System.IterationPath");
        var changedDate = FieldText(values, "System.ChangedDate");
        var changedBy = FieldText(values, "System.ChangedBy");
        var tags = FieldText(values, "System.Tags");

        var text = new StringBuilder();
        text.AppendLine($"AB#{workItemId} | {Or(type, "?")} | {Or(title, "(no title)")}");
        text.AppendLine($"  state={Or(state, "?")} reason={Or(reason, "-")} blocked={Or(blocked, "no")}");
        text.AppendLine($"  assignedTo={Or(assignedTo, "UNASSIGNED")}");
        text.AppendLine($"  iteration={Or(iteration, "-")}");
        text.AppendLine($"  changed={Or(changedDate, "?")} by {Or(changedBy, "?")}");

        if (!string.IsNullOrWhiteSpace(tags))
            text.AppendLine($"  tags={tags}");

        var parent = ParentId(root);
        if (parent is not null)
            text.AppendLine($"  parent=AB#{parent}");

        return text.ToString().TrimEnd();
    }

    public static string? ParentId(JsonElement root)
    {
        if (!root.TryGetProperty("relations", out var relations) || relations.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var relation in relations.EnumerateArray())
        {
            if (!relation.TryGetProperty("rel", out var rel)) continue;
            if (rel.GetString() != "System.LinkTypes.Hierarchy-Reverse") continue;
            if (!relation.TryGetProperty("url", out var url)) continue;

            var text = url.GetString();
            if (string.IsNullOrEmpty(text)) continue;

            var lastSlash = text.LastIndexOf('/');
            if (lastSlash < 0 || lastSlash >= text.Length - 1) continue;

            var candidate = text[(lastSlash + 1)..];
            if (int.TryParse(candidate, out _))
                return candidate;
        }

        return null;
    }

    public static string FieldText(JsonElement values, string refName)
    {
        if (!values.TryGetProperty(refName, out var value))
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

    private static string Or(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }
}
