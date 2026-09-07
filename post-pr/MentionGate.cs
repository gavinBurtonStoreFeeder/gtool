using Gavin.Sdk;

namespace Gavin.Plugins.PostPr;

public sealed record MentionFinding(string Location, IReadOnlyList<string> Mentions);

/// Scans the summary and every inline body. Blocked names come from MentionGuard's appsettings list.
public static class MentionGate
{
    public static IReadOnlyList<MentionFinding> Scan(string summary, IReadOnlyList<InlineComment> comments)
    {
        var findings = new List<MentionFinding>();

        Add("summary", summary);

        foreach (var comment in comments)
            Add(Label(comment), comment.Body);

        return findings;

        void Add(string location, string body)
        {
            var (blocked, found) = MentionGuard.Check(body);

            if (!blocked)
                return;

            findings.Add(new MentionFinding(
                location,
                found.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
        }
    }

    private static string Label(InlineComment c) =>
        c.StartLine is null ? $"{c.Path}:{c.Line}" : $"{c.Path}:{c.StartLine}-{c.Line}";
}
