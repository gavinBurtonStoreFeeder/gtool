namespace Gavin.Plugins.HideComment;

public sealed record PullRequestTarget(string Owner, string Repo, int Number, string Fragment)
{
    public bool NamesOneItem => Fragment.Length > 0;

    public string Describe() => $"{Owner}/{Repo} PR {Number}";
}

public sealed record PullRequestTargetParse(PullRequestTarget? Target, string Message)
{
    public bool IsRecognised => Target is not null;

    public static PullRequestTargetParse Found(PullRequestTarget target) => new(target, target.Describe());

    public static PullRequestTargetParse Rejected(string message) => new(null, message);
}

public static class PullRequestTargetParser
{
    public static PullRequestTargetParse Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return PullRequestTargetParse.Rejected("No url given.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return PullRequestTargetParse.Rejected($"Not a url: '{url}'");
        }

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestTargetParse.Rejected(
                "That is an api.github.com url. Paste the browser url instead, the one that reads /<owner>/<repo>/pull/<number>.");
        }

        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestTargetParse.Rejected($"Not a github.com url: '{uri.Host}'");
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length < 4)
        {
            return PullRequestTargetParse.Rejected(
                $"Cannot tell owner, repo and number from the path '{uri.AbsolutePath}'. Expected /<owner>/<repo>/pull/<number>.");
        }

        var kind = segments[2].ToLowerInvariant();

        if (kind != "pull" && kind != "pulls")
        {
            return PullRequestTargetParse.Rejected(
                $"Not a pull request url: expected /pull/<number>, got '/{kind}/'.");
        }

        if (!int.TryParse(segments[3], out var number) || number <= 0)
        {
            return PullRequestTargetParse.Rejected($"Not a pull request number: '{segments[3]}'");
        }

        return PullRequestTargetParse.Found(new PullRequestTarget(segments[0], segments[1], number, uri.Fragment));
    }
}
