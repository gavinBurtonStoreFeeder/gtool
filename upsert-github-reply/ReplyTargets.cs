using System.Text;
using System.Text.Json;

namespace Gavin.Plugins.UpsertGitHubReply;

public sealed record ReplyOutcome(bool IsSuccess, string Message, string? Url);

public abstract class ReplyTarget
{
    protected ReplyTarget(string owner, string repo)
    {
        Owner = owner;
        Repo = repo;
    }

    public string Owner { get; }
    public string Repo { get; }

    public abstract string Describe();

    /// True only where GitHub has a real reply endpoint, so the reply lands inside the original thread.
    public abstract bool IsThreaded { get; }

    public abstract string PostPath { get; }

    /// Where --update writes. Absent on a conversation, which names no comment to replace.
    public virtual string? UpdatePath => null;

    /// PATCH for a comment. A submitted review is replaced with PUT, which is the only verb its
    /// endpoint takes.
    public virtual string UpdateMethod => "PATCH";

    /// The api path of the thing being replied to, for --quote=enable. Absent where there is no
    /// original comment: a bare PR or issue url names a conversation, not something somebody said.
    public virtual string? QuoteSourcePath => null;

    public async Task<ReplyOutcome> SendAsync(IGitHubRunner gh, string body, bool dryRun, bool update)
    {
        var json = JsonSerializer.Serialize(new { body });
        var path = update ? UpdatePath! : PostPath;
        var method = update ? UpdateMethod : "POST";

        if (dryRun)
        {
            return new ReplyOutcome(true, $"dry run, would {method} {path}", null);
        }

        var result = await gh.SendJsonAsync(path, method, json);

        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
            return new ReplyOutcome(false, $"gh exited {result.ExitCode}: {detail.Trim()}", null);
        }

        return new ReplyOutcome(true, update ? "comment updated" : "reply posted", ReadHtmlUrl(result.Stdout));
    }

    public async Task<string> BuildQuotedBodyAsync(IGitHubRunner gh, string body)
    {
        if (QuoteSourcePath is null)
        {
            return body;
        }

        var result = await gh.GetAsync(QuoteSourcePath);
        if (result.ExitCode != 0)
        {
            return body;
        }

        var (author, quoted) = ReadAuthorAndBody(result.Stdout);

        // A review that carries only inline comments has an empty body, so there is genuinely
        // nothing to quote and a quote block would be all prefix and no content.
        if (string.IsNullOrWhiteSpace(quoted))
        {
            return body;
        }

        var builder = new StringBuilder();
        if (author is not null)
        {
            builder.AppendLine($"> @{author} wrote:");
            builder.AppendLine(">");
        }

        var lines = quoted.Replace("\r\n", "\n").Split('\n');
        var kept = Math.Min(lines.Length, MaxQuotedLines);
        for (var i = 0; i < kept; i++)
        {
            builder.AppendLine($"> {lines[i]}");
        }

        if (lines.Length > kept)
        {
            builder.AppendLine("> ...");
        }

        builder.AppendLine();
        builder.Append(body);
        return builder.ToString();
    }

    private const int MaxQuotedLines = 5;

    private static string? ReadHtmlUrl(string stdout)
    {
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.TryGetProperty("html_url", out var url) ? url.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string? author, string? body) ReadAuthorAndBody(string stdout)
    {
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var author = doc.RootElement.TryGetProperty("user", out var user)
                && user.TryGetProperty("login", out var login)
                    ? login.GetString()
                    : null;
            var body = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() : null;
            return (author, body);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}

/// An inline review comment. The only PR target GitHub lets you genuinely reply to.
public sealed class ReviewCommentTarget : ReplyTarget
{
    private readonly int _pullNumber;
    private readonly long _commentId;

    public ReviewCommentTarget(string owner, string repo, int pullNumber, long commentId)
        : base(owner, repo)
    {
        _pullNumber = pullNumber;
        _commentId = commentId;
    }

    public override string Describe() => $"inline review comment {_commentId} on {Owner}/{Repo}#{_pullNumber}";
    public override bool IsThreaded => true;
    public override string PostPath => $"repos/{Owner}/{Repo}/pulls/{_pullNumber}/comments/{_commentId}/replies";
    public override string? UpdatePath => $"repos/{Owner}/{Repo}/pulls/comments/{_commentId}";
}

/// A top level comment on a PR or issue. GitHub has no threading here, so the reply is a new comment.
public sealed class IssueCommentTarget : ReplyTarget
{
    private readonly int _number;
    private readonly long _commentId;

    public IssueCommentTarget(string owner, string repo, int number, long commentId)
        : base(owner, repo)
    {
        _number = number;
        _commentId = commentId;
    }

    public override string Describe() => $"top level comment {_commentId} on {Owner}/{Repo}#{_number}";
    public override bool IsThreaded => false;
    public override string PostPath => $"repos/{Owner}/{Repo}/issues/{_number}/comments";
    public override string? UpdatePath => $"repos/{Owner}/{Repo}/issues/comments/{_commentId}";
    public override string? QuoteSourcePath => $"repos/{Owner}/{Repo}/issues/comments/{_commentId}";
}

/// A submitted review. There is no reply endpoint for one, so this also becomes a new comment.
public sealed class ReviewTarget : ReplyTarget
{
    private readonly int _pullNumber;
    private readonly long _reviewId;

    public ReviewTarget(string owner, string repo, int pullNumber, long reviewId)
        : base(owner, repo)
    {
        _pullNumber = pullNumber;
        _reviewId = reviewId;
    }

    public override string Describe() => $"review {_reviewId} on {Owner}/{Repo}#{_pullNumber}";
    public override bool IsThreaded => false;
    public override string PostPath => $"repos/{Owner}/{Repo}/issues/{_pullNumber}/comments";
    public override string? UpdatePath => $"repos/{Owner}/{Repo}/pulls/{_pullNumber}/reviews/{_reviewId}";
    public override string UpdateMethod => "PUT";
    public override string? QuoteSourcePath => $"repos/{Owner}/{Repo}/pulls/{_pullNumber}/reviews/{_reviewId}";
}

/// A PR or issue with no fragment: the conversation itself.
public sealed class ConversationTarget : ReplyTarget
{
    private readonly int _number;
    private readonly string _kind;

    public ConversationTarget(string owner, string repo, int number, string kind)
        : base(owner, repo)
    {
        _number = number;
        _kind = kind;
    }

    public override string Describe() => $"{_kind} {Owner}/{Repo}#{_number}";
    public override bool IsThreaded => false;
    public override string PostPath => $"repos/{Owner}/{Repo}/issues/{_number}/comments";
}

public sealed class CommitCommentTarget : ReplyTarget
{
    private readonly string _sha;
    private readonly long _commentId;

    public CommitCommentTarget(string owner, string repo, string sha, long commentId)
        : base(owner, repo)
    {
        _sha = sha;
        _commentId = commentId;
    }

    public override string Describe() => $"commit comment {_commentId} on {Owner}/{Repo}@{_sha}";
    public override bool IsThreaded => false;
    public override string PostPath => $"repos/{Owner}/{Repo}/commits/{_sha}/comments";
    public override string? UpdatePath => $"repos/{Owner}/{Repo}/comments/{_commentId}";
    public override string? QuoteSourcePath => $"repos/{Owner}/{Repo}/comments/{_commentId}";
}
