using System.Text.Json;

namespace Gavin.Plugins.RequestReview;

public sealed record PullRequestReviewState(
    IReadOnlyList<string> PendingReviewerLogins,
    IReadOnlyList<string> ReviewedLogins);

public sealed record StateRead(PullRequestReviewState? State, string Message)
{
    public bool IsSuccess => State is not null;

    public static StateRead Found(PullRequestReviewState state) => new(state, "read");

    public static StateRead Failed(string message) => new(null, message);
}

public sealed record ReviewerDecision(ReviewerIdentity Reviewer, bool ShouldSend, string Reason);

public sealed record ReviewRequestEvent(string ReviewerLogin, DateTimeOffset CreatedAt);

public sealed record TimelineRead(IReadOnlyList<ReviewRequestEvent>? Events, string Message)
{
    public bool IsSuccess => Events is not null;

    public static TimelineRead Found(IReadOnlyList<ReviewRequestEvent> events) => new(events, "read");

    public static TimelineRead Failed(string message) => new(null, message);
}

public static class ReviewStateReader
{
    public static async Task<StateRead> ReadAsync(IGitHubRunner gh, PullRequestRef pullRequest)
    {
        var pull = await gh.GetAsync(pullRequest.PullPath);
        if (pull.ExitCode != 0)
        {
            return StateRead.Failed(Describe(pull, $"Could not read {pullRequest.Describe()}"));
        }

        var reviews = await gh.GetAsync(pullRequest.ReviewsPath);
        if (reviews.ExitCode != 0)
        {
            return StateRead.Failed(Describe(reviews, $"Could not read reviews on {pullRequest.Describe()}"));
        }

        try
        {
            return StateRead.Found(new PullRequestReviewState(
                PendingLogins(pull.Stdout),
                ReviewedLogins(reviews.Stdout)));
        }
        catch (JsonException error)
        {
            return StateRead.Failed($"GitHub returned something that is not the expected JSON: {error.Message}");
        }
    }

    public static async Task<TimelineRead> ReadRequestEventsAsync(IGitHubRunner gh, PullRequestRef pullRequest)
    {
        var timeline = await gh.GetAllPagesAsync(pullRequest.TimelinePath);
        if (timeline.ExitCode != 0)
        {
            return TimelineRead.Failed(Describe(timeline, $"Could not read the timeline of {pullRequest.Describe()}"));
        }

        try
        {
            return TimelineRead.Found(RequestEvents(timeline.Stdout));
        }
        catch (JsonException error)
        {
            return TimelineRead.Failed($"The timeline was not the expected JSON: {error.Message}");
        }
    }

    private static List<string> PendingLogins(string pullJson)
    {
        var logins = new List<string>();

        using var document = JsonDocument.Parse(pullJson);

        if (!document.RootElement.TryGetProperty("requested_reviewers", out var reviewers)
            || reviewers.ValueKind != JsonValueKind.Array)
        {
            return logins;
        }

        foreach (var reviewer in reviewers.EnumerateArray())
        {
            if (reviewer.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.String)
            {
                logins.Add(login.GetString()!);
            }
        }

        return logins;
    }

    private static List<string> ReviewedLogins(string reviewsJson)
    {
        var logins = new List<string>();

        using var document = JsonDocument.Parse(reviewsJson);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return logins;
        }

        foreach (var review in document.RootElement.EnumerateArray())
        {
            if (review.TryGetProperty("user", out var user)
                && user.TryGetProperty("login", out var login)
                && login.ValueKind == JsonValueKind.String)
            {
                var value = login.GetString()!;
                if (!logins.Contains(value, StringComparer.OrdinalIgnoreCase))
                {
                    logins.Add(value);
                }
            }
        }

        return logins;
    }

    private static List<ReviewRequestEvent> RequestEvents(string timelineJson)
    {
        var events = new List<ReviewRequestEvent>();

        using var document = JsonDocument.Parse(timelineJson);

        foreach (var page in Pages(document.RootElement))
        {
            foreach (var entry in page.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!entry.TryGetProperty("event", out var name)
                    || name.ValueKind != JsonValueKind.String
                    || name.GetString() != "review_requested")
                {
                    continue;
                }

                if (!entry.TryGetProperty("requested_reviewer", out var reviewer)
                    || !reviewer.TryGetProperty("login", out var login)
                    || login.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var createdAt = entry.TryGetProperty("created_at", out var created)
                    && created.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(created.GetString(), out var parsed)
                        ? parsed
                        : DateTimeOffset.MinValue;

                events.Add(new ReviewRequestEvent(login.GetString()!, createdAt));
            }
        }

        return events;
    }

    private static IEnumerable<JsonElement> Pages(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        var first = root.EnumerateArray().FirstOrDefault();

        if (first.ValueKind == JsonValueKind.Array)
        {
            foreach (var page in root.EnumerateArray())
            {
                yield return page;
            }
        }
        else
        {
            yield return root;
        }
    }

    private static string Describe(GhResult result, string prefix)
    {
        var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        return $"{prefix}: {detail.Trim()}";
    }
}

public static class ReviewerDecisions
{
    public static ReviewerDecision Decide(ReviewerIdentity reviewer, PullRequestReviewState state)
    {
        if (state.PendingReviewerLogins.Any(reviewer.MatchesPendingLogin))
        {
            return new ReviewerDecision(reviewer, false,
                "already requested and still pending, so a second request would notify nobody");
        }

        if (state.ReviewedLogins.Any(reviewer.MatchesReviewLogin))
        {
            return new ReviewerDecision(reviewer, true,
                "has reviewed before, so this asks for a fresh look");
        }

        if (reviewer.IsBot)
        {
            return new ReviewerDecision(reviewer, true,
                "bot reviewers never appear as pending, so this is sent without a no-op check");
        }

        return new ReviewerDecision(reviewer, true, "not requested and has not reviewed");
    }
}
