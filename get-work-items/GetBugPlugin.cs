using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.GetWorkItems;

public sealed class GetBugPlugin : IGavinPlugin
{
    public string Command => "get-bug";
    public string Description => "Read Azure DevOps Bug work items (compact summary, one field, or raw JSON)";

    public string HelpText => """
        Usage:
          gavin get-bug <work-item-id> [<work-item-id>...] [options]

        Options:
          --field <key>  Print one field's raw value instead of the summary.
          --list-fields  List the addressable fields and whether each is set.
          --json         Print the raw az JSON (verbose -- avoid for many items).

        Field keys are the SAME keys upsert-bug writes, so read and write always
        agree. Do not use raw ADO reference names -- several of them lie about
        what the field holds.

          description -> Description (ADO ref: Microsoft.VSTS.TCM.ReproSteps)
          resolution -> Resolution (ADO ref: Microsoft.VSTS.TCM.SystemInfo)
          hidden-resolution -> not on the form, checked by the Code Review rule (ADO ref: Microsoft.VSTS.Common.Resolution)
          acceptance-criteria -> Acceptance Criteria (ADO ref: Microsoft.VSTS.Common.AcceptanceCriteria)
          testing-criteria -> Testing Criteria

        Note: on Bug work items the "Description" field visible in the UI is stored
        in Microsoft.VSTS.TCM.ReproSteps (ADO's "Repro Steps"). Address by key.
        Unlike on PBIs, Microsoft.VSTS.Common.AcceptanceCriteria genuinely is the
        Acceptance Criteria field here -- there is no Dev Resolution field on Bugs,
        and SFScrum.Testing is not on the Bug form at all. A Bug carries none of the
        PII fields either, so nothing gates its move into Code Review on them.

        Default output is a compact summary per item: type, title, state, reason,
        blocked, assignee, iteration, last change, tags and parent. Reading many
        items at once is cheap because only the summary is printed.

        Examples:
          gavin get-bug 120351
          gavin get-bug 120351 120352
          gavin get-bug 120351 --field description
          gavin get-bug 120351 --list-fields
        """;

    private const string Org = "https://dev.azure.com/storefeeder";

    public Task<int> RunAsync(string[] args) =>
        new WorkItemReader(AzCli.RunAsync, Org, AdoFields.Bug.All, Command).RunAsync(args, HelpText);
}
