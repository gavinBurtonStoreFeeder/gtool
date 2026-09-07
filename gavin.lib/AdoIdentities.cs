using System.Text.Json;

namespace Gavin.Lib;

public sealed record AdoIdentity(string DisplayName, string MailAddress);

public delegate Task<(int ExitCode, string Stdout, string Stderr)> AzRunner(params string[] args);

/// Validates a person before a work item field is written to, so a mistyped name fails
/// with the list of people who would have worked rather than an opaque az error.
public static class AdoIdentities
{
    private const int MaxUsers = 1000;

    public static async Task<IReadOnlyList<AdoIdentity>> ListAsync(string org, AzRunner runAz)
    {
        var (exitCode, stdout, stderr) = await runAz(
            "devops", "user", "list",
            "--org", org,
            "--top", MaxUsers.ToString(),
            "--query", "items[].user.{displayName:displayName,mailAddress:mailAddress}",
            "--output", "json");

        if (exitCode != 0)
            throw new InvalidOperationException($"Could not list Azure DevOps users: {stderr.Trim()}");

        var identities = JsonSerializer.Deserialize<List<AdoIdentity>>(stdout, JsonOptions) ?? [];

        return identities
            .Where(identity => !string.IsNullOrWhiteSpace(identity.MailAddress))
            .OrderBy(identity => identity.MailAddress, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static AdoIdentity? Match(string value, IReadOnlyList<AdoIdentity> identities)
    {
        var wanted = value.Trim();

        return identities.FirstOrDefault(identity =>
            identity.MailAddress.Equals(wanted, StringComparison.OrdinalIgnoreCase)
            || identity.DisplayName.Equals(wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// People whose address or name contains any word of what was typed. Empty when nothing is close,
    /// which is the caller's cue to show everyone instead.
    public static IReadOnlyList<AdoIdentity> Suggestions(string value, IReadOnlyList<AdoIdentity> identities)
    {
        var words = value
            .Split([' ', '.', '@', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(word => word.Length >= 3)
            .ToList();

        if (words.Count == 0)
            return [];

        return identities
            .Where(identity => words.Any(word =>
                identity.MailAddress.Contains(word, StringComparison.OrdinalIgnoreCase)
                || identity.DisplayName.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public static string NotFoundMessage(string value, IReadOnlyList<AdoIdentity> identities)
    {
        var suggestions = Suggestions(value, identities);
        var shown = suggestions.Count > 0 ? suggestions : identities;

        var heading = suggestions.Count > 0
            ? $"'{value}' is not an Azure DevOps user. Did you mean:"
            : $"'{value}' is not an Azure DevOps user. Valid users:";

        var lines = shown.Select(identity => $"  {identity.MailAddress}  ({identity.DisplayName})");

        return heading + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }
}
