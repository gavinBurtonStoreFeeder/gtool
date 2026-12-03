using System.Text.Json;

namespace Gavin.Plugins.BetterAuthSignIn;

public sealed record RedirectParameters(string? Code, string? State, string? Error, string? ErrorDescription)
{
    public bool IsRefusal => Error is not null;
}

public sealed record ProviderError(string? Error, string? Description)
{
    public static ProviderError None { get; } = new(null, null);
    public bool IsEstablished => Error is not null || Description is not null;
}

public static class RedirectReader
{
    public static Uri? ReadUrl(string? locationHeader, string body, Uri relativeTo)
    {
        var raw = !string.IsNullOrWhiteSpace(locationHeader) ? locationHeader : ReadUrlProperty(body);
        if (raw is null || !Uri.TryCreate(relativeTo, raw, out var url))
            return null;
        return url;
    }

    public static RedirectParameters ReadParameters(Uri url)
    {
        var query = ParseQuery(url.Query);
        string? Get(string key) => query.GetValueOrDefault(key);
        return new RedirectParameters(Get("code"), Get("state"), Get("error"), Get("error_description"));
    }

    public static ProviderError ReadError(string body)
    {
        var root = TryParseObject(body);
        if (root is null)
            return ProviderError.None;
        using (root)
        {
            var error = ReadString(root.RootElement, "error") ?? ReadString(root.RootElement, "code");
            var description = ReadString(root.RootElement, "error_description") ?? ReadString(root.RootElement, "message");
            return new ProviderError(error, description);
        }
    }

    public static bool IsTwoFactorChallenge(string body)
    {
        var root = TryParseObject(body);
        if (root is null)
            return false;
        using (root)
            return root.RootElement.TryGetProperty("twoFactorRedirect", out var flag) && flag.ValueKind == JsonValueKind.True;
    }

    public static string? ReadAccessToken(string body)
    {
        var root = TryParseObject(body);
        if (root is null)
            return null;
        using (root)
            return ReadString(root.RootElement, "access_token");
    }

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.IndexOf('=');
            var key = split < 0 ? pair : pair[..split];
            var value = split < 0 ? "" : pair[(split + 1)..];
            result[Decode(key)] = Decode(value);
        }
        return result;
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string? ReadUrlProperty(string body)
    {
        var root = TryParseObject(body);
        if (root is null)
            return null;
        using (root)
            return ReadString(root.RootElement, "url");
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonDocument? TryParseObject(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return document;
            document.Dispose();
            return null;
        }
        catch (JsonException exception)
        {
            Console.Error.WriteLine($"Warning: the identity provider's response is not valid JSON, so it is read as empty: {exception.Message}");
            return null;
        }
    }
}
