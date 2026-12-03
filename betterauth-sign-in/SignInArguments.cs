using System.Text.Json;

namespace Gavin.Plugins.BetterAuthSignIn;

public sealed record SignInArguments(
    string? UserName,
    string? Email,
    string? ClientId,
    string ClientSecretFile,
    Uri RedirectUri,
    string? Resource,
    string Scope,
    Uri Authority,
    string OutFile,
    bool PrintClaims)
{
    public const string DEFAULT_AUTHORITY = "http://localhost:3000/api/auth";
    public const string DEFAULT_SCOPE = "openid profile email offline_access";
}

public abstract record ParsedArguments
{
    public sealed record Valid(SignInArguments Arguments) : ParsedArguments;
    public sealed record Invalid(IReadOnlyList<string> Problems) : ParsedArguments;
    public sealed record Help : ParsedArguments;

    public static ParsedArguments Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a.Equals("help", StringComparison.OrdinalIgnoreCase) || a == "--help"))
            return new Help();

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? outFile = null;
        var printClaims = false;
        var problems = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--out")
            {
                if (i + 1 < args.Length) outFile = args[++i];
                else problems.Add("--out was given with no file.");
            }
            else if (arg == "--claims")
                printClaims = true;
            else if (arg.Contains('=') && !arg.StartsWith("--"))
            {
                var split = arg.IndexOf('=');
                values[arg[..split]] = arg[(split + 1)..];
            }
            else
                problems.Add($"Unrecognised argument '{arg}'.");
        }

        var known = new[] { "user", "email", "client_id", "client_secret_file", "redirect_uri", "resource", "scope", "authority" };
        foreach (var key in values.Keys.Where(k => !known.Contains(k, StringComparer.OrdinalIgnoreCase)))
            problems.Add($"Unrecognised argument '{key}='.");
        foreach (var pair in values.Where(p => p.Value.Length == 0))
            problems.Add($"{pair.Key}= was given with no value.");

        string? Get(string key) => values.GetValueOrDefault(key) is { Length: > 0 } value ? value : null;

        var userName = Get("user");
        var email = Get("email");
        if (userName is null && email is null)
            problems.Add("Pass user=<persona> or email=<email>.");
        if (userName is not null && email is not null)
            problems.Add("Pass user= or email=, not both.");

        var secretFile = Get("client_secret_file");
        if (secretFile is null)
            problems.Add("client_secret_file= is required.");

        var redirect = ParseUri(Get("redirect_uri"), "redirect_uri", required: true, problems);
        var authority = ParseUri(Get("authority") ?? SignInArguments.DEFAULT_AUTHORITY, "authority", required: true, problems);

        if (outFile is null && !problems.Any(p => p.StartsWith("--out")))
            problems.Add("--out <file> is required.");

        if (problems.Count > 0)
            return new Invalid(problems);

        return new Valid(new SignInArguments(
            userName, email, Get("client_id"), secretFile!, redirect!, Get("resource"),
            Get("scope") ?? SignInArguments.DEFAULT_SCOPE, authority!, outFile!, printClaims));
    }

    private static Uri? ParseUri(string? value, string name, bool required, List<string> problems)
    {
        if (value is null)
        {
            if (required) problems.Add($"{name}= is required.");
            return null;
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return uri;
        problems.Add($"{name}= must be an absolute http or https url.");
        return null;
    }
}

public abstract record ClientSecretRead
{
    public sealed record Read(string? ClientId, string Secret) : ClientSecretRead
    {
        public override string ToString() => $"Read({ClientId})";
    }

    public sealed record Unreadable(string Reason) : ClientSecretRead;

    public static ClientSecretRead Parse(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.Length == 0)
            return new Unreadable("The client secret file is empty.");

        if (!trimmed.StartsWith('{'))
            return new Read(null, trimmed);

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            string? Find(params string[] names) =>
                document.RootElement.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String && names.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                    .Select(p => p.Value.GetString())
                    .FirstOrDefault(v => !string.IsNullOrEmpty(v));

            var secret = Find("secret", "clientSecret", "client_secret");
            return secret is null
                ? new Unreadable("The client secret file is JSON but has no 'secret' property.")
                : new Read(Find("clientId", "client_id"), secret);
        }
        catch (JsonException exception)
        {
            return new Unreadable($"The client secret file starts with '{{' but is not valid JSON: {exception.Message}");
        }
    }
}

public abstract record ClaimsRead
{
    public sealed record Decoded(string Json) : ClaimsRead;

    public sealed record NotDecoded(string Reason) : ClaimsRead;
}

public static class JwtClaims
{
    public static ClaimsRead ReadPayload(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
            return new ClaimsRead.NotDecoded("The access token is not a JWT, so there are no claims to print.");
        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(padded));
            return new ClaimsRead.Decoded(JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return new ClaimsRead.NotDecoded($"The access token has three parts but its payload cannot be decoded: {exception.Message}");
        }
    }
}
