namespace Gavin.Plugins.RequestReview;

public sealed record PullRequestRef(string Owner, string Repo, int Number)
{
    public string RequestedReviewersPath => $"repos/{Owner}/{Repo}/pulls/{Number}/requested_reviewers";
    public string PullPath => $"repos/{Owner}/{Repo}/pulls/{Number}";
    public string ReviewsPath => $"repos/{Owner}/{Repo}/pulls/{Number}/reviews?per_page=100";
    public string TimelinePath => $"repos/{Owner}/{Repo}/issues/{Number}/timeline?per_page=100";

    public string Describe() => $"{Owner}/{Repo} PR {Number}";
}

public sealed record PullRequestUrlParse(PullRequestRef? PullRequest, string Message)
{
    public bool IsRecognised => PullRequest is not null;

    public static PullRequestUrlParse Found(PullRequestRef pullRequest) => new(pullRequest, pullRequest.Describe());

    public static PullRequestUrlParse Rejected(string message) => new(null, message);
}

public static class PullRequestUrlParser
{
    public static PullRequestUrlParse Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return PullRequestUrlParse.Rejected("No url given.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return PullRequestUrlParse.Rejected($"Not a url: '{url}'");
        }

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestUrlParse.Rejected(
                "That is an api.github.com url. Paste the browser url instead, the one that reads /<owner>/<repo>/pull/<number>.");
        }

        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestUrlParse.Rejected($"Not a github.com url: '{uri.Host}'");
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length < 4)
        {
            return PullRequestUrlParse.Rejected(
                $"Cannot tell owner, repo and number from the path '{uri.AbsolutePath}'. Expected /<owner>/<repo>/pull/<number>.");
        }

        var kind = segments[2].ToLowerInvariant();

        if (kind == "issues")
        {
            return PullRequestUrlParse.Rejected(
                "That is an issue url. Reviews are requested on pull requests, so paste the /pull/<number> url.");
        }

        if (kind != "pull" && kind != "pulls")
        {
            return PullRequestUrlParse.Rejected(
                $"Not a pull request url: expected /pull/<number>, got '/{kind}/'.");
        }

        if (!int.TryParse(segments[3], out var number) || number <= 0)
        {
            return PullRequestUrlParse.Rejected($"Not a pull request number: '{segments[3]}'");
        }

        return PullRequestUrlParse.Found(new PullRequestRef(segments[0], segments[1], number));
    }
}
