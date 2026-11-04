using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.GetWorkItems;

public sealed class GetFeaturePlugin : IGavinPlugin
{
    public string Command => "get-feature";
    public string Description => "Read Azure DevOps Feature work items (compact summary, one field, or raw JSON)";

    public string HelpText => """
        Usage:
          gavin get-feature <work-item-id> [<work-item-id>...] [options]

        Options:
          --field <key>  Print one field's raw value instead of the summary.
          --list-fields  List the addressable fields and whether each is set.
          --json         Print the raw az JSON (verbose -- avoid for many items).

        Field keys are the SAME keys upsert-feature writes, so read and write always
        agree. A Feature exposes only these:

          description -> Description
          acceptance-criteria -> Acceptance Criteria (ADO ref: Microsoft.VSTS.Common.AcceptanceCriteria)

        As on Bugs, and unlike on PBIs, Microsoft.VSTS.Common.AcceptanceCriteria
        genuinely is the Acceptance Criteria here. A Feature has only six states,
        with no Code Review, Test Planning, Testing or Ready For Live, so most of
        the process rules that gate a PBI do not apply to one.

        Default output is a compact summary per item: type, title, state, reason,
        blocked, assignee, iteration, last change, tags and parent. Reading many
        items at once is cheap because only the summary is printed.

        Examples:
          gavin get-feature 118537
          gavin get-feature 118537 --field acceptance-criteria
          gavin get-feature 118537 --list-fields
        """;

    private const string Org = "https://dev.azure.com/storefeeder";

    public Task<int> RunAsync(string[] args) =>
        new WorkItemReader(AzCli.RunAsync, Org, AdoFields.Feature.All, Command).RunAsync(args, HelpText);
}
