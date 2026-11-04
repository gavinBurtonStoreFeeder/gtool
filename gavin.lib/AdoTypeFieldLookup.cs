using System.Text.Json;

namespace Gavin.Lib;

public sealed record AdoTypeField(string Name, string RefName);

public static class AdoTypeFieldLookup
{
    public static List<AdoTypeField> Parse(string json)
    {
        var fields = new List<AdoTypeField>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                return fields;

            foreach (var element in value.EnumerateArray())
            {
                var name = element.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var refName = element.TryGetProperty("referenceName", out var refElement) ? refElement.GetString() : null;

                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(refName))
                    fields.Add(new AdoTypeField(name, refName));
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return fields;
    }

    public static bool Has(IReadOnlyList<AdoTypeField> fields, string refName)
    {
        foreach (var field in fields)
        {
            if (field.RefName.Equals(refName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static List<AdoTypeField> EveryFieldNamed(IReadOnlyList<AdoTypeField> fields, string name)
    {
        var matches = new List<AdoTypeField>();

        foreach (var field in fields)
        {
            if (field.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                matches.Add(field);
        }

        return matches;
    }
}
