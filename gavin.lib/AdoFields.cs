namespace Gavin.Lib;

/// <param name="Key">Stable friendly key used on the command line by every gavin plugin.</param>
/// <param name="RefName">The ADO field reference name to read or patch.</param>
/// <param name="Label">What the field is actually called in the StoreFeeder Classic UI.</param>
/// <param name="Warning">Set when RefName lies about the field's purpose.</param>
/// <param name="ExpectedFormat">The format the ADO field itself holds, which decides whether content is converted before upload.</param>
public sealed record AdoField(
    string Key,
    string RefName,
    string Label,
    string? Warning = null,
    ExpectedFormat ExpectedFormat = ExpectedFormat.Html,
    IReadOnlyList<string>? AllowedValues = null);

public enum ExpectedFormat
{
    Html = 1,
    PlainText,
    MarkDown,
}

/// Single source of truth for the StoreFeeder Classic work item fields, shared by every
/// gavin plugin that reads or writes them. PBI, Bug and Feature each get their own fully
/// independent set of fields below. They happen to share some reference names today, but
/// nothing here assumes that stays true, so a divergence discovered on one type (as already
/// happened for Description and Acceptance Criteria) can never silently carry a stale
/// assumption into another type.
public static class AdoFields
{
    /// PBI / story fields.
    public static class Pbi
    {
        public static readonly AdoField Title = new(
            "title",
            "System.Title",
            "Title",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AssignedTo = new(
            "assigned-to",
            "System.AssignedTo",
            "Assigned To",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AreaPath = new(
            "area-path",
            "System.AreaPath",
            "Area Path",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField Description = new(
            "description",
            "System.Description",
            "Description");

        public static readonly AdoField ProposedSolution = new(
            "proposed-solution",
            "Microsoft.VSTS.Common.Resolution",
            "Proposed Solution",
            "Reference name says Resolution, but this field is Proposed Solution.");

        public static readonly AdoField AcceptanceCriteria = new(
            "acceptance-criteria",
            "SFScrum.Testing",
            "Acceptance Criteria",
            "Reference name says Testing, but this field is the Acceptance Criteria.");

        public static readonly AdoField TestingCriteria = new(
            "testing-criteria",
            "Custom.TestingCriteria",
            "Testing Criteria");

        /// On PBIs, Microsoft.VSTS.Common.AcceptanceCriteria is NOT the Acceptance Criteria --
        /// it is Dev Resolution. The real Acceptance Criteria on a PBI is SFScrum.Testing above.
        public static readonly AdoField DevResolution = new(
            "dev-resolution",
            "Microsoft.VSTS.Common.AcceptanceCriteria",
            "Dev Resolution",
            "Reference name says AcceptanceCriteria, but this field is Dev Resolution. "
            + "The real Acceptance Criteria is SFScrum.Testing (key: acceptance-criteria).");

        public static readonly AdoField PiiAffected = new(
            "pii-affected",
            "Custom.Personallyidentifiableinformationaffected",
            "Personally identifiable information affected",
            ExpectedFormat: ExpectedFormat.PlainText,
            AllowedValues: ["no", "yes"]);

        public static readonly AdoField DpiaRequired = new(
            "dpia-required",
            "Custom.DpiaRequired",
            "Dpia Required",
            ExpectedFormat: ExpectedFormat.PlainText,
            AllowedValues: ["no", "yes"]);

        public static readonly AdoField DpiaDecisionSummary = new(
            "dpia-decision-summary",
            "Custom.Dpiadecisionsummary",
            "Dpia decision summary");

        public static readonly AdoField RequiresLiveTesting = new(
            "requires-live-testing",
            "Custom.Requireslivetesting",
            "Requires live testing",
            ExpectedFormat: ExpectedFormat.PlainText,
            AllowedValues: ["true", "false"]);

        public static readonly AdoField LiveTestingNote = new(
            "live-testing-note",
            "Custom.LiveTestingNote",
            "Live Testing Note",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly IReadOnlyList<AdoField> All =
        [
            Title,
            AssignedTo,
            AreaPath,
            Description,
            ProposedSolution,
            AcceptanceCriteria,
            TestingCriteria,
            DevResolution,
            PiiAffected,
            DpiaRequired,
            DpiaDecisionSummary,
            RequiresLiveTesting,
            LiveTestingNote,
        ];
    }

    /// Bug fields. Description lives in Repro Steps, and Acceptance Criteria is the genuine
    /// Microsoft.VSTS.Common.AcceptanceCriteria field -- unlike on PBIs, the reference name
    /// does not lie here, so no warning is attached. SFScrum.Testing is not on the Bug form at
    /// all (writes succeed via the API but are invisible), and there is no separate Dev
    /// Resolution field on Bugs, so Bugs have no dev-resolution key.
    public static class Bug
    {
        public static readonly AdoField Title = new(
            "title",
            "System.Title",
            "Title",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AssignedTo = new(
            "assigned-to",
            "System.AssignedTo",
            "Assigned To",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AreaPath = new(
            "area-path",
            "System.AreaPath",
            "Area Path",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField Description = new(
            "description",
            "Microsoft.VSTS.TCM.ReproSteps",
            "Description",
            "On Bug work items, reference name says ReproSteps, but this field is Description.");

        public static readonly AdoField Resolution = new(
            "resolution",
            "Microsoft.VSTS.TCM.SystemInfo",
            "Resolution",
            "On Bug work items, reference name says SystemInfo, but this field is Resolution.");

        /// The Resolution field the Code Review transition rule checks, which the Bug form does not show.
        public static readonly AdoField HiddenResolution = new(
            "hidden-resolution",
            "Microsoft.VSTS.Common.Resolution",
            "Hidden Resolution",
            "Not on the Bug form; set only to satisfy the Code Review rule.");

        public static readonly AdoField AcceptanceCriteria = new(
            "acceptance-criteria",
            "Microsoft.VSTS.Common.AcceptanceCriteria",
            "Acceptance Criteria");

        public static readonly AdoField TestingCriteria = new(
            "testing-criteria",
            "Custom.TestingCriteria",
            "Testing Criteria");

        /// ADO always requires this on a Bug and gives it no default, so a create that omits it is rejected.
        public static readonly AdoField DiscoveryAndLiveStatus = new(
            "discovery-and-live-status",
            "Custom.DiscoveryandLiveStatus",
            "Discovery and Live Status",
            ExpectedFormat: ExpectedFormat.PlainText,
            AllowedValues:
            [
                "LIVE",
                "Test Env - Also on LIVE",
                "Test Env - LIVE Check Required",
                "Test Env - Not on LIVE",
            ]);

        public static readonly AdoField RequiresLiveTesting = new(
            "requires-live-testing",
            "Custom.Requireslivetesting",
            "Requires live testing",
            ExpectedFormat: ExpectedFormat.PlainText,
            AllowedValues: ["true", "false"]);

        public static readonly AdoField LiveTestingNote = new(
            "live-testing-note",
            "Custom.LiveTestingNote",
            "Live Testing Note",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly IReadOnlyList<AdoField> All =
        [
            Title,
            AssignedTo,
            AreaPath,
            Description,
            Resolution,
            HiddenResolution,
            AcceptanceCriteria,
            TestingCriteria,
            DiscoveryAndLiveStatus,
            RequiresLiveTesting,
            LiveTestingNote,
        ];
    }

    /// Feature fields. Features only expose Description and Acceptance Criteria in the ADO
    /// UI. As on Bugs (and unlike on PBIs), Microsoft.VSTS.Common.AcceptanceCriteria genuinely
    /// is the Acceptance Criteria field here, so no warning is attached.
    public static class Feature
    {
        public static readonly AdoField Title = new(
            "title",
            "System.Title",
            "Title",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AssignedTo = new(
            "assigned-to",
            "System.AssignedTo",
            "Assigned To",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField AreaPath = new(
            "area-path",
            "System.AreaPath",
            "Area Path",
            ExpectedFormat: ExpectedFormat.PlainText);

        public static readonly AdoField Description = new(
            "description",
            "System.Description",
            "Description");

        public static readonly AdoField AcceptanceCriteria = new(
            "acceptance-criteria",
            "Microsoft.VSTS.Common.AcceptanceCriteria",
            "Acceptance Criteria");

        public static readonly IReadOnlyList<AdoField> All =
        [
            Title,
            AssignedTo,
            AreaPath,
            Description,
            AcceptanceCriteria,
        ];
    }

    public static AdoField? ByKey(string key, IReadOnlyList<AdoField> fields) =>
        fields.FirstOrDefault(field => field.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static AdoField? ByRefName(string refName, IReadOnlyList<AdoField> fields) =>
        fields.FirstOrDefault(field => field.RefName.Equals(refName, StringComparison.OrdinalIgnoreCase));

    /// Accepts either a friendly key or a raw reference name, resolved against a specific
    /// field list (e.g. Pbi.All, Bug.All or Feature.All).
    public static AdoField? Resolve(string keyOrRefName, IReadOnlyList<AdoField> fields) =>
        ByKey(keyOrRefName, fields) ?? ByRefName(keyOrRefName, fields);

    public static string KeyList(IReadOnlyList<AdoField> fields) =>
        string.Join(", ", fields.Select(field => field.Key));

    public static IReadOnlyList<AdoField> ForWorkItemType(string workItemType) =>
        workItemType.Trim() switch
        {
            var type when type.Equals("Product Backlog Item", StringComparison.OrdinalIgnoreCase) => Pbi.All,
            var type when type.Equals("Bug", StringComparison.OrdinalIgnoreCase) => Bug.All,
            var type when type.Equals("Feature", StringComparison.OrdinalIgnoreCase) => Feature.All,
            _ => [],
        };

    public static string ValueList(AdoField field) =>
        string.Join(", ", field.AllowedValues ?? []);

    public static bool TryNormaliseValue(AdoField field, string raw, out string normalised)
    {
        var trimmed = raw.Trim();

        if (field.AllowedValues is null || field.AllowedValues.Count == 0)
        {
            normalised = trimmed;
            return true;
        }

        foreach (var allowed in field.AllowedValues)
        {
            if (allowed.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                normalised = allowed;
                return true;
            }
        }

        normalised = trimmed;
        return false;
    }
}
