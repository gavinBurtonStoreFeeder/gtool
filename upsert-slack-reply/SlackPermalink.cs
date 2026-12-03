using System.Text.RegularExpressions;

namespace Gavin.Plugins.UpsertSlackReply;

public sealed record SlackPermalink(string Origin, string Channel, string MessageTs, string? ThreadTs)
{
    public string ReplyThreadTs => ThreadTs ?? MessageTs;

    public bool NamesAThreadedReply => ThreadTs is not null && ThreadTs != MessageTs;

    public string PermalinkFor(string messageTs, string threadTs) =>
        $"{Origin}/archives/{Channel}/p{messageTs.Replace(".", "")}"
        + (messageTs == threadTs ? "" : $"?thread_ts={threadTs}&cid={Channel}");
}

public sealed record SlackPermalinkParse(SlackPermalink? Link, string Message)
{
    public bool IsRecognised => Link is not null;

    public static SlackPermalinkParse Rejected(string message) => new(null, message);
}

public static partial class SlackPermalinkParser
{
    private const string Expected = "Expected https://<workspace>.slack.com/archives/<channel>/p<digits>, optionally with ?thread_ts=<ts>.";

    [GeneratedRegex(@"^/archives/([A-Z0-9]+)/p(\d{7,})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex PathPattern();

    [GeneratedRegex(@"^\d+\.\d{6}$")]
    private static partial Regex TsPattern();

    public static SlackPermalinkParse Parse(string url)
    {
        var trimmed = url.Trim();

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return SlackPermalinkParse.Rejected($"Not a url: '{url}'. {Expected}");
        }

        if (!uri.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase))
        {
            return SlackPermalinkParse.Rejected($"Not a Slack url: '{uri.Host}'. {Expected}");
        }

        var match = PathPattern().Match(uri.AbsolutePath);

        if (!match.Success)
        {
            return SlackPermalinkParse.Rejected($"Not a Slack message permalink: '{url}'. {Expected}");
        }

        var digits = match.Groups[2].Value;
        var messageTs = digits[..^6] + "." + digits[^6..];
        var threadTs = QueryValue(uri.Query, "thread_ts");

        if (threadTs is not null && !TsPattern().IsMatch(threadTs))
        {
            return SlackPermalinkParse.Rejected($"thread_ts '{threadTs}' is not a Slack timestamp such as 1789642121.073269.");
        }

        return new SlackPermalinkParse(
            new SlackPermalink($"{uri.Scheme}://{uri.Host}", match.Groups[1].Value.ToUpperInvariant(), messageTs, threadTs),
            "");
    }

    private static string? QueryValue(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.IndexOf('=');

            if (split > 0 && pair[..split].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                var value = Uri.UnescapeDataString(pair[(split + 1)..]);
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }
}
