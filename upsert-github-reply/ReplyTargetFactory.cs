namespace Gavin.Plugins.UpsertGitHubReply;

/// Carries the reason when no target could be built, so an unparseable url and a recognised but
/// unsupported one give different messages instead of one shrug.
public sealed record TargetParse(ReplyTarget? Target, string Message)
{
    public bool IsRecognised => Target is not null;

    public static TargetParse Found(ReplyTarget target) => new(target, target.Describe());
    public static TargetParse Rejected(string message) => new(null, message);
}

public static class ReplyTargetFactory
{
    public static TargetParse Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return TargetParse.Rejected("No url given.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return TargetParse.Rejected($"Not a url: '{url}'");
        }

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return TargetParse.Rejected(
                "That is an api.github.com url. Paste the browser url instead, the one with the #discussion_r or #issuecomment fragment, because only that says which kind of entity you mean.");
        }

        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase))
        {
            return TargetParse.Rejected($"Not a github.com url: '{uri.Host}'");
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length < 4)
        {
            return TargetParse.Rejected(
                $"Cannot tell owner, repo and entity from the path '{uri.AbsolutePath}'. Expected /<owner>/<repo>/<pull|issues|commit|discussions>/<id>.");
        }

        var owner = segments[0];
        var repo = segments[1];
        var kind = segments[2].ToLowerInvariant();
        var id = segments[3];
        var fragment = uri.Fragment.TrimStart('#');

        return kind switch
        {
            "pull" => ParsePull(owner, repo, id, fragment),
            "issues" => ParseIssue(owner, repo, id, fragment),
            "commit" => ParseCommit(owner, repo, id, fragment),
            "discussions" => TargetParse.Rejected(
                "Discussions are not supported. Replying to one needs the GraphQL addDiscussionComment mutation and a node id, which is a different path from every other entity here."),
            _ => TargetParse.Rejected($"Unsupported entity kind '{segments[2]}' in '{uri.AbsolutePath}'."),
        };
    }

    private static TargetParse ParsePull(string owner, string repo, string id, string fragment)
    {
        if (!int.TryParse(id, out var pullNumber) || pullNumber <= 0)
        {
            return TargetParse.Rejected($"'{id}' is not a pull request number.");
        }

        if (TryTakeId(fragment, "discussion_r", out var reviewCommentId))
        {
            return TargetParse.Found(new ReviewCommentTarget(owner, repo, pullNumber, reviewCommentId));
        }

        if (TryTakeId(fragment, "issuecomment-", out var issueCommentId))
        {
            return TargetParse.Found(new IssueCommentTarget(owner, repo, pullNumber, issueCommentId));
        }

        if (TryTakeId(fragment, "pullrequestreview-", out var reviewId))
        {
            return TargetParse.Found(new ReviewTarget(owner, repo, pullNumber, reviewId));
        }

        if (fragment.Length > 0)
        {
            return TargetParse.Rejected($"Unrecognised pull request fragment '#{fragment}'.");
        }

        return TargetParse.Found(new ConversationTarget(owner, repo, pullNumber, "pull request"));
    }

    private static TargetParse ParseIssue(string owner, string repo, string id, string fragment)
    {
        if (!int.TryParse(id, out var number) || number <= 0)
        {
            return TargetParse.Rejected($"'{id}' is not an issue number.");
        }

        if (TryTakeId(fragment, "issuecomment-", out var commentId))
        {
            return TargetParse.Found(new IssueCommentTarget(owner, repo, number, commentId));
        }

        if (fragment.Length > 0)
        {
            return TargetParse.Rejected($"Unrecognised issue fragment '#{fragment}'.");
        }

        return TargetParse.Found(new ConversationTarget(owner, repo, number, "issue"));
    }

    private static TargetParse ParseCommit(string owner, string repo, string sha, string fragment)
    {
        if (!IsSha(sha))
        {
            return TargetParse.Rejected($"'{sha}' is not a commit sha.");
        }

        if (TryTakeId(fragment, "commitcomment-", out var commentId))
        {
            return TargetParse.Found(new CommitCommentTarget(owner, repo, sha, commentId));
        }

        return TargetParse.Rejected(
            "A commit url with no #commitcomment- fragment names the commit itself, which has nothing to reply to.");
    }

    private static bool TryTakeId(string fragment, string prefix, out long id)
    {
        id = 0;
        if (!fragment.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return long.TryParse(fragment[prefix.Length..], out id) && id > 0;
    }

    private static bool IsSha(string value) =>
        value.Length >= 7 && value.All(Uri.IsHexDigit);
}
