using System.Text.RegularExpressions;

namespace Gavin.Sdk;

public static class WorkItemLinkGuard
{
    private static readonly Regex TokenPattern = new(
        @"(?<![0-9A-Za-z])AB#(\d+)(?!\d)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BranchNumberPattern = new(
        @"(?<![0-9A-Za-z])AB[#-](\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingNumberPattern = new(
        @"^(\d+)",
        RegexOptions.Compiled);

    public static string? OwnNumberFromBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
            return null;

        var tokenMatch = BranchNumberPattern.Match(branch);
        if (tokenMatch.Success)
            return tokenMatch.Groups[1].Value;

        var leadingMatch = LeadingNumberPattern.Match(branch.Trim());
        return leadingMatch.Success ? leadingMatch.Groups[1].Value : null;
    }

    public static string[] ForeignTokens(string text, string? ownNumber)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var foreign = new List<string>();

        foreach (Match match in TokenPattern.Matches(text))
        {
            if (ownNumber is not null && match.Groups[1].Value == ownNumber)
                continue;

            if (!foreign.Contains(match.Value))
                foreign.Add(match.Value);
        }

        return foreign.ToArray();
    }

    public static int BlockIfForeignTokensFound(string text, string? ownNumber, string? branch, string context)
    {
        var foreign = ForeignTokens(text, ownNumber);

        if (foreign.Length == 0)
            return -1;

        Console.Error.WriteLine($"BLOCKED: {context} names work item(s) that are not this branch's: {string.Join(", ", foreign)}");

        Console.Error.WriteLine(ownNumber is null
            ? $"Branch {branch} carries no work item number, so no AB# token belongs in it."
            : $"Branch {branch} is AB#{ownNumber}.");

        Console.Error.WriteLine("AB# is not a citation. Azure DevOps files a pull request link on every work item it");
        Console.Error.WriteLine("finds in a title, description or commit message, so this would attach this PR to it.");
        Console.Error.WriteLine("Write the bare number (work item 117831), its plain URL, or the other repo's PR URL.");
        return 1;
    }
}
