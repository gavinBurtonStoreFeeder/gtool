namespace Gavin.Lib;

public enum AssignmentChangeKind
{
    LeaveAsIs,
    FromFile,
    Clear,
    Contradictory,
}

public sealed record AssignmentChange(AssignmentChangeKind Kind, string Refusal)
{
    public const string UnassignFlag = "--unassign";

    public static bool IsUnassignFlag(string arg) =>
        arg.Trim().Equals(UnassignFlag, StringComparison.OrdinalIgnoreCase);

    public static AssignmentChange Decide(bool unassignRequested, string? assignedToFile) =>
        (unassignRequested, assignedToFile) switch
        {
            (true, not null) => new AssignmentChange(
                AssignmentChangeKind.Contradictory,
                $"{UnassignFlag} was given alongside {assignedToFile}, which names someone to assign. Remove one."),
            (true, null) => new AssignmentChange(AssignmentChangeKind.Clear, ""),
            (false, not null) => new AssignmentChange(AssignmentChangeKind.FromFile, ""),
            (false, null) => new AssignmentChange(AssignmentChangeKind.LeaveAsIs, ""),
        };
}
