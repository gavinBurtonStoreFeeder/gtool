namespace Gavin.Plugins.UpsertPullRequest;

public enum DraftIntent
{
    LeaveAlone,
    Draft,
    Ready,
}

public sealed record DraftArgument(DraftIntent Intent, bool IsUnderstood, string Rejection)
{
    public static readonly DraftArgument Absent = new(DraftIntent.LeaveAlone, true, "");

    public static DraftArgument Parse(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" => new DraftArgument(DraftIntent.Draft, true, ""),
        "false" => new DraftArgument(DraftIntent.Ready, true, ""),
        _ => new DraftArgument(DraftIntent.LeaveAlone, false, $"draft must be true or false. Got {value}."),
    };

    public bool AsksForAChange => Intent != DraftIntent.LeaveAlone;

    public bool AsksForDraft => Intent == DraftIntent.Draft;
}

public sealed record PullRequestState(bool Exists, int Number, string State, bool IsDraft, string Url)
{
    public static readonly PullRequestState None = new(false, 0, "", false, "");

    public bool IsOpen => State.Equals("OPEN", StringComparison.OrdinalIgnoreCase);

    public string ReviewReadiness => IsDraft ? "draft" : "ready for review";
}
