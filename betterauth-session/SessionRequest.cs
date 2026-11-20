namespace Gavin.Plugins.BetterAuthSession;

public enum SessionRequestKind
{
    Run,
    ShowHelp,
    Rejected,
}

public sealed record SessionRequest(SessionRequestKind Kind, string User, string BaseUrl, string OutPath, IReadOnlyList<string> Problems)
{
    public const string AuthPath = "/api/auth";

    public static SessionRequest Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "help" or "--help" or "-h"))
            return new SessionRequest(SessionRequestKind.ShowHelp, "", "", "", []);

        string? user = null;
        string? baseUrl = null;
        string? outPath = null;
        var problems = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("user=", StringComparison.OrdinalIgnoreCase))
                user = arg[5..].Trim();
            else if (arg.StartsWith("base=", StringComparison.OrdinalIgnoreCase))
                baseUrl = arg[5..].Trim();
            else if (arg.StartsWith("--out=", StringComparison.Ordinal))
                outPath = arg[6..].Trim();
            else if (arg == "--out")
            {
                if (i + 1 < args.Length)
                    outPath = args[++i].Trim();
                else
                    problems.Add("--out was given with no file after it.");
            }
            else
                problems.Add($"Unknown argument '{arg}'.");
        }

        if (string.IsNullOrEmpty(user))
            problems.Add("user=<persona> is required, e.g. user=kaaj-multi-admin.");

        if (string.IsNullOrEmpty(baseUrl))
            problems.Add("base=<BetterAuth base url> is required, e.g. base=http://localhost:3021.");
        else
            baseUrl = ValidateBaseUrl(baseUrl, problems);

        if (outPath is not null && outPath.Length == 0)
            problems.Add("--out was given an empty file name.");
        else if (outPath is null && !problems.Any(p => p.StartsWith("--out", StringComparison.Ordinal)))
            problems.Add("--out <file> is required: the cookie is only ever written to a file.");

        return problems.Count > 0
            ? new SessionRequest(SessionRequestKind.Rejected, user ?? "", baseUrl ?? "", outPath ?? "", problems)
            : new SessionRequest(SessionRequestKind.Run, user!, baseUrl!, outPath!, []);
    }

    private static string ValidateBaseUrl(string raw, List<string> problems)
    {
        var trimmed = raw.TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            problems.Add($"base= must be an absolute http or https url, got '{raw}'.");
            return trimmed;
        }

        if (trimmed.EndsWith(AuthPath, StringComparison.OrdinalIgnoreCase))
            problems.Add($"base= is the BetterAuth origin without {AuthPath}, e.g. base={trimmed[..^AuthPath.Length]}.");

        return trimmed;
    }
}
