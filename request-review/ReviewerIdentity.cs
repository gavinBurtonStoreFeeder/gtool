namespace Gavin.Plugins.RequestReview;

public sealed record ReviewerIdentity(string RequestLogin, string TimelineLogin, string ReviewLogin, bool IsBot)
{
    public const string CopilotRequestLogin = "copilot-pull-request-reviewer[bot]";
    public const string CopilotTimelineLogin = "Copilot";
    public const string CopilotReviewLogin = "copilot-pull-request-reviewer";

    public static ReviewerIdentity Copilot { get; } =
        new(CopilotRequestLogin, CopilotTimelineLogin, CopilotReviewLogin, true);

    public static ReviewerIdentity For(string login)
    {
        var trimmed = login.Trim();

        return IsAnyCopilotSpelling(trimmed) ? Copilot : new ReviewerIdentity(trimmed, trimmed, trimmed, false);
    }

    public static bool IsAnyCopilotSpelling(string login) =>
        login.Equals(CopilotRequestLogin, StringComparison.OrdinalIgnoreCase)
        || login.Equals(CopilotTimelineLogin, StringComparison.OrdinalIgnoreCase)
        || login.Equals(CopilotReviewLogin, StringComparison.OrdinalIgnoreCase);

    public bool MatchesTimelineLogin(string login) =>
        login.Equals(TimelineLogin, StringComparison.OrdinalIgnoreCase)
        || (IsBot && IsAnyCopilotSpelling(login));

    public bool MatchesReviewLogin(string login) =>
        login.Equals(ReviewLogin, StringComparison.OrdinalIgnoreCase)
        || (IsBot && IsAnyCopilotSpelling(login));

    public bool MatchesPendingLogin(string login) =>
        login.Equals(RequestLogin, StringComparison.OrdinalIgnoreCase)
        || (IsBot && IsAnyCopilotSpelling(login));

    public string Describe() => IsBot ? $"{TimelineLogin} (sent as {RequestLogin})" : RequestLogin;
}
