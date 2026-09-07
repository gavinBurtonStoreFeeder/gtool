using System.Text.Encodings.Web;
using System.Text.Json;

namespace Gavin.Plugins.PostPr;

/// Body of POST /repos/{owner}/{repo}/pulls/{n}/reviews.
/// No commit_id: GitHub anchors to current head, so a mid-review push fails rather than half-lands.
public static class ReviewPayload
{
    public static string? EventFor(string state) => state switch
    {
        "approve" => "APPROVE",
        "request-changes" => "REQUEST_CHANGES",
        "comment" => "COMMENT",
        _ => null,
    };

    public static string Build(string body, string state, IReadOnlyList<InlineComment> comments)
    {
        var payload = new Dictionary<string, object?>
        {
            ["body"] = body,
            ["event"] = EventFor(state),
        };

        // Omitted, not empty: a present array asserts the review's full inline set.
        if (comments.Count > 0)
            payload["comments"] = comments.Select(Serialise).ToList();

        return JsonSerializer.Serialize(payload, Options);
    }

    private static Dictionary<string, object?> Serialise(InlineComment c)
    {
        var map = new Dictionary<string, object?>
        {
            ["path"] = c.Path,
            ["line"] = c.Line,
            ["side"] = c.Side,
            ["body"] = c.Body,
        };

        if (c.StartLine is not null)
        {
            map["start_line"] = c.StartLine;
            map["start_side"] = c.Side;
        }

        return map;
    }

    // Never embedded in HTML, so relaxed: the HTML-safe default makes --dry-run output unreadable.
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
