using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.GetWorkItems;

public sealed class GetPbiPlugin : IGavinPlugin
{
    public string Command => "get-pbi";
    public string Description => "Read Azure DevOps Product Backlog Items (compact summary, one field, or raw JSON)";

    public string HelpText => """
        Usage:
          gavin get-pbi <work-item-id> [<work-item-id>...] [options]

        Options:
          --field <key>  Print one field's raw value instead of the summary.
          --list-fields  List the addressable fields and whether each is set.
          --json         Print the raw az JSON (verbose -- avoid for many items).

        Field keys are the SAME keys upsert-pbi writes, so read and write always
        agree. Do not use raw ADO reference names -- several of them lie about
        what the field holds. Reference names are accepted but reported back
        against their true meaning.

          description -> Description
          proposed-solution -> Proposed Solution
          acceptance-criteria -> Acceptance Criteria (ADO ref: SFScrum.Testing)
          testing-criteria -> Testing Criteria
          dev-resolution -> Dev Resolution (ADO ref: ...AcceptanceCriteria)
          pii-affected -> Personally identifiable information affected
          dpia-required -> Dpia Required
          dpia-decision-summary -> Dpia decision summary

        Note the trap: the ADO field literally named AcceptanceCriteria is the
        Dev Resolution. The real Acceptance Criteria is SFScrum.Testing. Address
        fields by key and this never bites.

        Default output is a compact summary per item: type, title, state, reason,
        blocked, assignee, iteration, last change, tags and parent. Reading many
        items at once is cheap because only the summary is printed.

        Examples:
          gavin get-pbi 105774
          gavin get-pbi 105774 113229 117386
          gavin get-pbi 105774 --field acceptance-criteria
          gavin get-pbi 105774 --list-fields
        """;

    private const string Org = "https://dev.azure.com/storefeeder";

    public Task<int> RunAsync(string[] args) =>
        new WorkItemReader(AzCli.RunAsync, Org, AdoFields.Pbi.All, Command).RunAsync(args, HelpText);
}
