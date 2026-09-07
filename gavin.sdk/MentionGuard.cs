using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gavin.Sdk;

public static class MentionGuard
{
    private static readonly string[] FallbackBlockedMentions =
    [
        "copilot",
        "github-copilot",
        "chatgpt-codex-connector",
        "codex",
        "claude",
        "claude-code",
    ];

    private static readonly Lazy<string[]> BlockedMentions = new(LoadBlockedMentions);

    private static readonly Regex AtMentionPattern = new(
        @"@([a-zA-Z0-9_-]+)",
        RegexOptions.Compiled);

    public static (bool blocked, string[] found) Check(string body)
    {
        var blocked = BlockedMentions.Value;
        var found = new List<string>();

        foreach (Match match in AtMentionPattern.Matches(body))
        {
            var name = match.Groups[1].Value;

            if (blocked.Any(b => string.Equals(b, name, StringComparison.OrdinalIgnoreCase)))
                found.Add(match.Value);
        }

        return (found.Count > 0, found.ToArray());
    }

    public static int BlockIfMentionsFound(string body, string context)
    {
        var (isBlocked, found) = Check(body);

        if (!isBlocked)
            return -1;

        Console.Error.WriteLine($"BLOCKED: body contains AI agent mention(s) that would trigger a bot response: {string.Join(", ", found)}");
        Console.Error.WriteLine($"Context: {context}");
        Console.Error.WriteLine("Remove the @-mention from the body file and retry.");
        return 1;
    }

    private static string[] LoadBlockedMentions()
    {
        try
        {
            var exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var configPath = Path.Combine(exeDir, "appsettings.json");

            if (!File.Exists(configPath))
                return FallbackBlockedMentions;

            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));

            if (!doc.RootElement.TryGetProperty("BlockedMentions", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return FallbackBlockedMentions;

            var list = new List<string>();

            foreach (var item in arr.EnumerateArray())
            {
                if (item.GetString() is { } value && value.Length > 0)
                    list.Add(value);
            }

            return list.Count > 0 ? list.ToArray() : FallbackBlockedMentions;
        }
        catch
        {
            return FallbackBlockedMentions;
        }
    }
}
