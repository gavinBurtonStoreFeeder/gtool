using System.Globalization;

namespace Gavin.Plugins.BetterAuthSession;

public sealed record SessionCookie(bool IsFound, string Name, string Value, DateTimeOffset? ExpiresUtc)
{
    public static readonly SessionCookie NotFound = new(false, "", "", null);

    public const string SessionTokenSuffix = "session_token";

    public string CookieHeader => $"{Name}={Value}";

    public string ExpiryText => ExpiresUtc is { } expires
        ? expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
        : "end of browser session (no Expires or Max-Age)";

    public static SessionCookie FromSetCookieHeaders(IEnumerable<string> setCookieHeaders, DateTimeOffset now)
    {
        foreach (var header in setCookieHeaders)
        {
            var parts = header.Split(';');
            var nameValue = parts[0];
            var equals = nameValue.IndexOf('=');
            if (equals <= 0)
                continue;

            var name = nameValue[..equals].Trim();
            var value = nameValue[(equals + 1)..].Trim();
            if (!name.EndsWith(SessionTokenSuffix, StringComparison.Ordinal) || value.Length == 0)
                continue;

            var expires = ReadExpiry(parts.Skip(1), now);
            if (expires is { } at && at <= now)
                continue;

            return new SessionCookie(true, name, value, expires);
        }

        return NotFound;
    }

    private static DateTimeOffset? ReadExpiry(IEnumerable<string> attributes, DateTimeOffset now)
    {
        DateTimeOffset? fromExpires = null;
        foreach (var attribute in attributes)
        {
            var equals = attribute.IndexOf('=');
            if (equals <= 0)
                continue;

            var key = attribute[..equals].Trim();
            var raw = attribute[(equals + 1)..].Trim();

            if (key.Equals("Max-Age", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
                return now.AddSeconds(seconds);

            if (key.Equals("Expires", StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                fromExpires = at;
        }

        return fromExpires;
    }
}
