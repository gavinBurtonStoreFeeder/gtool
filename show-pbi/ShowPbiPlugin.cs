using System.Diagnostics;
using System.Text.Json;
using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.ShowPbi;

public sealed class ShowPbiPlugin : IGavinPlugin
{
    public string Command => "show-pbi";
    public string Description => "Read Azure DevOps work items (compact summary, one field, or raw JSON)";

    public string HelpText => """
        Usage:
          gavin show-pbi <work-item-id> [<work-item-id>...] [options]

        Options:
          --field <key>  Print one field's raw value instead of the summary.
          --list-fields  List the addressable fields and whether each is set.
          --json         Print the raw az JSON (verbose -- avoid for many items).

        Field keys are the SAME keys upsert-pbi writes, so read and write always
        agree. Do not use raw ADO reference names -- several of them lie about
        what the field holds. Reference names are accepted but reported back
        against their true meaning.

          description         -> Description
          proposed-solution   -> Proposed Solution
          acceptance-criteria -> Acceptance Criteria    (ADO ref: SFScrum.Testing)
          testing-criteria    -> Testing Criteria
          dev-resolution      -> Dev Resolution         (ADO ref: ...AcceptanceCriteria)

        Note the trap: the ADO field literally named AcceptanceCriteria is the
        Dev Resolution. The real Acceptance Criteria is SFScrum.Testing. Address
        fields by key and this never bites.

        Default output is a compact summary per item: type, title, state, reason,
        blocked, assignee, iteration, last change, tags and parent. Reading many
        items at once is cheap because only the summary is printed.

        Examples:
          gavin show-pbi 105774
          gavin show-pbi 105774 113229 117386
          gavin show-pbi 105774 --field acceptance-criteria
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private static IReadOnlyList<AdoField> Fields => AdoFields.Pbi.All;

    public async Task<int> RunAsync(string[] args)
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
                        return Error($"--field needs a field key. One of: {AdoFields.KeyList(Fields)}");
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
                    Console.WriteLine(HelpText);
                    return 0;
                default:
                    var id = arg.TrimStart('#').Replace("AB#", "", StringComparison.OrdinalIgnoreCase);
                    if (!int.TryParse(id, out _))
                        return Error($"Not a work item id: '{arg}'");
                    workItemIds.Add(id);
                    break;
            }
        }

        if (workItemIds.Count == 0)
            return Error("Usage: gavin show-pbi <work-item-id> [<work-item-id>...] [--field <key>] [--list-fields] [--json]");

        AdoField? requestedField = null;
        if (singleField is not null)
        {
            requestedField = AdoFields.Resolve(singleField, Fields);
            if (requestedField is null)
                return Error($"Unknown field '{singleField}'. One of: {AdoFields.KeyList(Fields)}");
        }

        var failures = 0;

        foreach (var workItemId in workItemIds)
        {
            var (exitCode, stdout, stderr) = await RunAz(
                "boards", "work-item", "show",
                "--id", workItemId, "--org", Org,
                "--output", "json");

            if (exitCode != 0)
            {
                Console.Error.WriteLine($"FAIL AB#{workItemId}: {FirstLine(stderr)}");
                failures++;
                continue;
            }

            if (rawJson)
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
                if (!doc.RootElement.TryGetProperty("fields", out var fields))
                {
                    Console.Error.WriteLine($"FAIL AB#{workItemId}: no fields in response");
                    failures++;
                    continue;
                }

                if (listFields)
                {
                    Console.WriteLine($"AB#{workItemId} addressable fields:");
                    foreach (var field in Fields)
                    {
                        var isSet = !string.IsNullOrWhiteSpace(FieldText(fields, field.RefName));
                        Console.WriteLine($"  {field.Key} -> {field.Label} [{field.RefName}] {(isSet ? "set" : "not set")}");
                        if (field.Warning is not null)
                            Console.WriteLine($"    NOTE: {field.Warning}");
                    }
                    continue;
                }

                if (requestedField is not null)
                {
                    Console.WriteLine($"--- AB#{workItemId} {requestedField.Label} (key: {requestedField.Key}, ADO ref: {requestedField.RefName})");
                    if (requestedField.Warning is not null)
                        Console.WriteLine($"    NOTE: {requestedField.Warning}");

                    var value = FieldText(fields, requestedField.RefName);
                    Console.WriteLine(string.IsNullOrWhiteSpace(value) ? "    (not set)" : value);
                    continue;
                }

                PrintSummary(workItemId, doc.RootElement, fields);
            }
        }

        return failures > 0 ? 1 : 0;
    }

    private static void PrintSummary(string workItemId, JsonElement root, JsonElement fields)
    {
        var type = FieldText(fields, "System.WorkItemType");
        var title = FieldText(fields, "System.Title");
        var state = FieldText(fields, "System.State");
        var reason = FieldText(fields, "System.Reason");
        var blocked = FieldText(fields, "Microsoft.VSTS.CMMI.Blocked");
        var assignedTo = FieldText(fields, "System.AssignedTo");
        var iteration = FieldText(fields, "System.IterationPath");
        var changedDate = FieldText(fields, "System.ChangedDate");
        var changedBy = FieldText(fields, "System.ChangedBy");
        var tags = FieldText(fields, "System.Tags");

        Console.WriteLine($"AB#{workItemId} | {Or(type, "?")} | {Or(title, "(no title)")}");
        Console.WriteLine($"  state={Or(state, "?")} reason={Or(reason, "-")} blocked={Or(blocked, "no")}");
        Console.WriteLine($"  assignedTo={Or(assignedTo, "UNASSIGNED")}");
        Console.WriteLine($"  iteration={Or(iteration, "-")}");
        Console.WriteLine($"  changed={Or(changedDate, "?")} by {Or(changedBy, "?")}");

        if (!string.IsNullOrWhiteSpace(tags))
            Console.WriteLine($"  tags={tags}");

        var parent = ParentId(root);
        if (parent is not null)
            Console.WriteLine($"  parent=AB#{parent}");
    }

    private static string? ParentId(JsonElement root)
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
            if (lastSlash >= 0 && lastSlash < text.Length - 1)
                return text[(lastSlash + 1)..];
        }

        return null;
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

    private static string Or(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }

    // az is a .cmd wrapping python; invoke python directly so cmd.exe cannot mangle arguments.
    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAz(params string[] azArgs)
    {
        var psi = new ProcessStartInfo(@"C:\Program Files\Microsoft SDKs\Azure\CLI2\python.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-IBm");
        psi.ArgumentList.Add("azure.cli");
        foreach (var arg in azArgs)
            psi.ArgumentList.Add(arg);
        psi.Environment["AZ_INSTALLER"] = "MSI";

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
