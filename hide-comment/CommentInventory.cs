using System.Text.Json;

namespace Gavin.Plugins.HideComment;

public enum CommentKind
{
    Conversation,
    Review,
    InlineReview,
}

public sealed record PullRequestComment(
    string NodeId,
    string Url,
    CommentKind Kind,
    string AuthorLogin,
    bool IsMinimized,
    DateTimeOffset CreatedAt,
    string Excerpt)
{
    public string Describe() => $"{Kind} {Url}: {Excerpt}";

    public bool IsWrittenBy(string login) => AuthorLogin.Equals(login, StringComparison.OrdinalIgnoreCase);

    public bool EndsWithFragment(string fragment) => Url.EndsWith(fragment, StringComparison.OrdinalIgnoreCase);
}

public sealed record CommentInventory(string ViewerLogin, IReadOnlyList<PullRequestComment> Comments);

public sealed record CommentInventoryRead(CommentInventory? Inventory, string Message)
{
    public bool IsSuccess => Inventory is not null;

    public static CommentInventoryRead Found(CommentInventory inventory) => new(inventory, "read");

    public static CommentInventoryRead Failed(string message) => new(null, message);
}

public static class CommentInventoryQuery
{
    private const string CommentFields = "id url isMinimized createdAt bodyText author { login }";

    public static string BuildRequestJson(PullRequestTarget target)
    {
        var query = $$"""
            query($owner: String!, $repo: String!, $number: Int!) {
              viewer { login }
              repository(owner: $owner, name: $repo) {
                pullRequest(number: $number) {
                  comments(first: 100) { pageInfo { hasNextPage } nodes { {{CommentFields}} } }
                  reviews(first: 100) { pageInfo { hasNextPage } nodes { {{CommentFields}} } }
                  reviewThreads(first: 100) {
                    pageInfo { hasNextPage }
                    nodes { comments(first: 100) { pageInfo { hasNextPage } nodes { {{CommentFields}} } } }
                  }
                }
              }
            }
            """;

        return JsonSerializer.Serialize(new
        {
            query,
            variables = new { owner = target.Owner, repo = target.Repo, number = target.Number },
        });
    }
}

public static class CommentInventoryParser
{
    public static CommentInventoryRead Parse(string json)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return CommentInventoryRead.Failed("GitHub returned something that is not json.");
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("errors", out var errors))
            {
                return CommentInventoryRead.Failed($"GitHub reported errors: {errors.GetRawText()}");
            }

            if (!root.TryGetProperty("data", out var data)
                || !data.TryGetProperty("viewer", out var viewer)
                || !viewer.TryGetProperty("login", out var viewerLogin))
            {
                return CommentInventoryRead.Failed("The response carried no signed-in user.");
            }

            if (!data.TryGetProperty("repository", out var repository)
                || repository.ValueKind != JsonValueKind.Object
                || !repository.TryGetProperty("pullRequest", out var pullRequest)
                || pullRequest.ValueKind != JsonValueKind.Object)
            {
                return CommentInventoryRead.Failed("No such pull request.");
            }

            var comments = new List<PullRequestComment>();

            var conversation = ReadPage(pullRequest.GetProperty("comments"), CommentKind.Conversation, "the conversation", comments);
            if (conversation is not null)
            {
                return CommentInventoryRead.Failed(conversation);
            }

            var reviews = ReadPage(pullRequest.GetProperty("reviews"), CommentKind.Review, "the reviews", comments);
            if (reviews is not null)
            {
                return CommentInventoryRead.Failed(reviews);
            }

            var threads = pullRequest.GetProperty("reviewThreads");
            if (threads.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean())
            {
                return CommentInventoryRead.Failed("More than 100 review threads. Nothing was read, so nothing can be half-hidden.");
            }

            foreach (var thread in threads.GetProperty("nodes").EnumerateArray())
            {
                var inline = ReadPage(thread.GetProperty("comments"), CommentKind.InlineReview, "a review thread", comments);
                if (inline is not null)
                {
                    return CommentInventoryRead.Failed(inline);
                }
            }

            return CommentInventoryRead.Found(new CommentInventory(viewerLogin.GetString() ?? "", comments));
        }
    }

    private static string? ReadPage(JsonElement page, CommentKind kind, string where, List<PullRequestComment> into)
    {
        if (page.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean())
        {
            return $"More than 100 items in {where}. Nothing was read, so nothing can be half-hidden.";
        }

        foreach (var node in page.GetProperty("nodes").EnumerateArray())
        {
            var author = node.TryGetProperty("author", out var authorElement) && authorElement.ValueKind == JsonValueKind.Object
                ? authorElement.GetProperty("login").GetString() ?? ""
                : "";

            into.Add(new PullRequestComment(
                node.GetProperty("id").GetString() ?? "",
                node.GetProperty("url").GetString() ?? "",
                kind,
                author,
                node.GetProperty("isMinimized").GetBoolean(),
                node.GetProperty("createdAt").GetDateTimeOffset(),
                Excerpt(node.GetProperty("bodyText").GetString() ?? "")));
        }

        return null;
    }

    private static string Excerpt(string text)
    {
        var flat = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return flat.Length <= 60 ? flat : flat[..60] + "...";
    }
}
