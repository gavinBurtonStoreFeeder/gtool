using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gavin.Lib;

public sealed record FieldValue(AdoField Field, string Value);

public sealed record RequiredField(string RefName, string? DeclaredDefault);

public sealed record WorkItemWriteResult(
    bool Ok,
    string Problem,
    IReadOnlyList<string> Supplied,
    IReadOnlyList<string> Defaulted)
{
    public static WorkItemWriteResult Refused(string problem) => new(false, problem, [], []);
}

public static class WorkItemFieldDefaults
{
    public const string DiscoveryAndLiveStatusUnchecked = "Test Env - LIVE Check Required";
    public const string NotStarted = "<p>This has not been started, so it is not resolved yet.</p>";

    private static readonly Dictionary<string, string> WhereAdoDeclaresNone = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Custom.DiscoveryandLiveStatus"] = DiscoveryAndLiveStatusUnchecked,
        ["Microsoft.VSTS.TCM.SystemInfo"] = NotStarted,
    };

    public static IReadOnlyList<string> AlwaysKeptFilledOn(string workItemType) =>
        workItemType.Equals("Bug", StringComparison.OrdinalIgnoreCase)
            ? ["Microsoft.VSTS.TCM.SystemInfo"]
            : [];

    public static bool TryGet(string refName, out string value) =>
        WhereAdoDeclaresNone.TryGetValue(refName, out value!);
}

public static class WorkItemFieldWriter
{
    private const string AdoResource = "499b84ac-1321-427f-aa17-267ca6975798";
    private const string ApiVersion = "api-version=7.0";
    private const string PatchContentType = "Content-Type=application/json-patch+json";

    private static readonly Dictionary<string, string> ReadBackAs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System.AreaId"] = "System.AreaPath",
        ["System.IterationId"] = "System.IterationPath",
    };

    public static string StoredAs(string refName) =>
        ReadBackAs.TryGetValue(refName, out var stored) ? stored : refName;

    public static bool IsUnset(JsonObject fields, string refName)
    {
        var stored = StoredAs(refName);
        return !fields.TryGetPropertyValue(stored, out var value)
            || value is null
            || (value.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetValue<string>()));
    }

    public static bool TryDefaultFor(RequiredField required, out string value)
    {
        if (!string.IsNullOrWhiteSpace(required.DeclaredDefault))
        {
            value = required.DeclaredDefault;
            return true;
        }

        return WorkItemFieldDefaults.TryGet(required.RefName, out value);
    }

    public static IReadOnlyList<RequiredField> RequiredFields(JsonNode? workItemType) =>
        workItemType?["fields"] is not JsonArray entries
            ? []
            : entries
                .OfType<JsonObject>()
                .Where(entry => entry["alwaysRequired"]?.GetValue<bool>() == true)
                .Select(entry => new RequiredField(
                    entry["referenceName"]?.GetValue<string>() ?? string.Empty,
                    entry["defaultValue"]?.GetValue<string>()))
                .Where(required => required.RefName.Length > 0)
                .DistinctBy(required => required.RefName, StringComparer.OrdinalIgnoreCase)
                .ToList();

    public static IReadOnlyList<RequiredField> ToFill(
        JsonObject fields, IReadOnlyList<RequiredField> required, IReadOnlyList<FieldValue> supplied, string workItemType)
    {
        var given = supplied.Select(item => item.Field.RefName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = required.Select(item => item.RefName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = WorkItemFieldDefaults.AlwaysKeptFilledOn(workItemType)
            .Where(refName => !known.Contains(refName))
            .Select(refName => new RequiredField(refName, null));

        return required
            .Concat(kept)
            .Where(item => !given.Contains(item.RefName))
            .Where(item => IsUnset(fields, item.RefName))
            .ToList();
    }

    public static IReadOnlyList<string> WithoutAnyDefault(IReadOnlyList<RequiredField> toFill) =>
        toFill.Where(item => !TryDefaultFor(item, out _)).Select(item => item.RefName).ToList();

    public static IReadOnlyDictionary<string, string> DefaultsFor(IReadOnlyList<RequiredField> toFill)
    {
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in toFill)
        {
            if (TryDefaultFor(item, out var value)) defaults[item.RefName] = value;
        }

        return defaults;
    }

    public static JsonArray BuildPatch(IReadOnlyList<FieldValue> supplied, IReadOnlyDictionary<string, string> defaults)
    {
        var patch = new JsonArray();
        foreach (var (field, value) in supplied)
            patch.Add(Operation(field.RefName, value));
        foreach (var (refName, value) in defaults)
            patch.Add(Operation(refName, value));
        return patch;
    }

    public static async Task<WorkItemWriteResult> WriteAsync(
        string org, string project, string workItemType, string id, IReadOnlyList<FieldValue> supplied)
    {
        if (supplied.Count == 0) return WorkItemWriteResult.Refused("No fields to write.");

        var item = await ReadJsonAsync($"{org}/_apis/wit/workitems/{id}?{ApiVersion}");
        if (!item.Ok) return WorkItemWriteResult.Refused(item.Problem);
        if (item.Value?["fields"] is not JsonObject fields)
            return WorkItemWriteResult.Refused($"AB#{id} returned no fields.");

        var type = await ReadJsonAsync(
            $"{org}/{Uri.EscapeDataString(project)}/_apis/wit/workitemtypes/{Uri.EscapeDataString(workItemType)}?{ApiVersion}");
        if (!type.Ok) return WorkItemWriteResult.Refused(type.Problem);

        var toFill = ToFill(fields, RequiredFields(type.Value), supplied, workItemType);
        var blocked = WithoutAnyDefault(toFill);
        if (blocked.Count > 0)
        {
            return WorkItemWriteResult.Refused(
                $"AB#{id} is missing required field(s) that neither ADO nor this tool can fill for you: "
                + $"{string.Join(", ", blocked)}. Supply a file for each and re-run.");
        }

        var defaults = DefaultsFor(toFill);
        var patch = BuildPatch(supplied, defaults);

        var bodyPath = Path.Combine(Path.GetTempPath(), $"gavin-patch-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(bodyPath, patch.ToJsonString());

        try
        {
            var (exitCode, _, stderr) = await AzCli.RunAsync(
                "rest", "--method", "PATCH",
                "--uri", $"{org}/_apis/wit/workitems/{id}?{ApiVersion}",
                "--resource", AdoResource,
                "--headers", PatchContentType,
                "--body", $"@{bodyPath}");

            if (exitCode != 0) return WorkItemWriteResult.Refused(stderr.Trim());
        }
        finally
        {
            try { File.Delete(bodyPath); } catch (IOException) { }
        }

        return new WorkItemWriteResult(
            true,
            string.Empty,
            supplied.Select(item => item.Field.Key).ToList(),
            defaults.Keys.ToList());
    }

    private static JsonObject Operation(string refName, string value) => new()
    {
        ["op"] = "add",
        ["path"] = $"/fields/{refName}",
        ["value"] = value,
    };

    private static async Task<(bool Ok, string Problem, JsonNode? Value)> ReadJsonAsync(string uri)
    {
        var (exitCode, stdout, stderr) = await AzCli.RunAsync(
            "rest", "--method", "GET", "--uri", uri, "--resource", AdoResource);

        if (exitCode != 0) return (false, stderr.Trim(), null);

        try
        {
            return (true, string.Empty, JsonNode.Parse(stdout));
        }
        catch (JsonException error)
        {
            return (false, $"Could not read {uri}: {error.Message}", null);
        }
    }
}
