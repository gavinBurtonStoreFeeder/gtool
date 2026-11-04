namespace Gavin.Lib;

public static class AdoPiiRules
{
    public static readonly IReadOnlyList<string> StatesRequiringPii =
    [
        "Ready for Development",
        "In Progress",
        "Code Review",
        "Ready for Testing",
        "Testing",
        "Ready For Regression",
        "Ready For Live",
    ];

    public static readonly IReadOnlyList<string> StatesRequiringDpiaWhenPiiAffected =
    [
        "Ready for Development",
        "In Progress",
        "Code Review",
        "Ready for Testing",
        "Testing",
        "Failed Testing",
        "Ready For Regression",
        "Ready For Live",
    ];

    public const string PiiAffectedValue = "yes";

    public static bool RequiresPii(string state) =>
        Contains(StatesRequiringPii, state);

    public static bool RequiresDpia(string state, string piiValue) =>
        piiValue.Trim().Equals(PiiAffectedValue, StringComparison.OrdinalIgnoreCase)
        && Contains(StatesRequiringDpiaWhenPiiAffected, state);

    private static bool Contains(IReadOnlyList<string> states, string state)
    {
        foreach (var candidate in states)
        {
            if (candidate.Equals(state.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
