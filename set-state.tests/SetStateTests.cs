using FluentAssertions;
using Gavin.Lib;
using Gavin.Plugins.SetState;
using Gavin.Sdk;
using Xunit;

namespace SetState.Tests;

/// Records every az invocation so a test can assert what was NOT called, which is how the
/// no-pointless-write and no-write-on-an-impossible-transition guarantees are proved.
internal sealed class FakeAz : IAzRunner
{
    public List<string[]> Calls { get; } = [];

    /// Work item state keyed by id, so a batch can mix items in different states.
    public Dictionary<string, (string Type, string Title, string State)> Items { get; } = [];

    /// Returned instead of echoing the requested state, for the disagreement case.
    public string? ForceLandedState { get; set; }

    public Dictionary<string, string> StatesByType { get; } = [];
    public HashSet<string> FailShowFor { get; } = [];
    public HashSet<string> FailStatesForType { get; } = [];

    public Dictionary<string, (string Pii, string Dpia)> PiiByItem { get; } = [];

    public HashSet<string> FailFieldListForType { get; } = [];

    public string? FailUpdateWith { get; set; }

    public Task<AzResult> RunAsync(params string[] args)
    {
        Calls.Add(args);
        return Task.FromResult(Answer(args));
    }

    private AzResult Answer(string[] args)
    {
        if (args.Contains("workitemtypestates"))
        {
            var type = TypeRouteParameter(args);
            if (FailStatesForType.Contains(type))
                return new AzResult(1, "", "TF400813: no access to the process");

            return StatesByType.TryGetValue(type, out var json)
                ? new AzResult(0, json, "")
                : new AzResult(1, "", $"no fixture states for {type}");
        }

        if (args.Contains("workitemtypesfield"))
        {
            var type = TypeRouteParameter(args);
            if (FailFieldListForType.Contains(type))
                return new AzResult(1, "", "TF400813: no access to the process");

            return new AzResult(0, Fixtures.TypeFieldsJson(type), "");
        }

        var id = ValueAfter(args, "--id") ?? "";

        if (args.Contains("update"))
        {
            if (FailUpdateWith is not null)
                return new AzResult(1, "", FailUpdateWith);

            var landed = ForceLandedState ?? ValueAfter(args, "--state") ?? "";
            var existing = Items.TryGetValue(id, out var item) ? item : (Type: "Bug", Title: "a bug", State: "New");
            return new AzResult(0, Fixtures.WorkItem(existing.Type, existing.Title, landed), "");
        }

        if (FailShowFor.Contains(id))
            return new AzResult(1, "", "TF401232: Work item does not exist\nsecond line of the error");

        if (!Items.TryGetValue(id, out var found))
            return new AzResult(1, "", $"no fixture work item for {id}");

        var pii = PiiByItem.TryGetValue(id, out var answers) ? answers : (Pii: "", Dpia: "");
        return new AzResult(0, Fixtures.WorkItem(found.Type, found.Title, found.State, pii.Pii, pii.Dpia), "");
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var index = Array.IndexOf(args, flag);
        return index >= 0 && index < args.Length - 1 ? args[index + 1] : null;
    }

    private static string TypeRouteParameter(string[] args)
    {
        var arg = args.FirstOrDefault(candidate => candidate.StartsWith("type=", StringComparison.Ordinal));
        return arg is null ? "" : arg["type=".Length..];
    }

    public IEnumerable<string[]> ShowCalls =>
        Calls.Where(call => call.Contains("work-item") && call.Contains("show"));

    public IEnumerable<string[]> UpdateCalls =>
        Calls.Where(call => call.Contains("work-item") && call.Contains("update"));

    public IEnumerable<string[]> StateListCalls =>
        Calls.Where(call => call.Contains("workitemtypestates"));

    public IEnumerable<string[]> FieldListCalls =>
        Calls.Where(call => call.Contains("workitemtypesfield"));

    public static FakeAz WithBug(string id, string state)
    {
        var az = new FakeAz();
        az.Items[id] = ("Bug", "a bug", state);
        az.StatesByType["Bug"] = Fixtures.BugStatesJson;
        return az;
    }

    public static FakeAz WithPbi(string id, string state, string pii = "", string dpia = "")
    {
        var az = new FakeAz();
        az.Items[id] = ("Product Backlog Item", "a story", state);
        az.StatesByType["Product Backlog Item"] = Fixtures.PbiStatesJson;
        az.PiiByItem[id] = (pii, dpia);
        return az;
    }
}

public class NormaliseIdTests
{
    [Theory]
    [InlineData("120533", "120533")]
    [InlineData("AB#120533", "120533")]
    [InlineData("ab#120533", "120533")]
    [InlineData("Ab#120533", "120533")]
    [InlineData("#120533", "120533")]
    [InlineData("  120533  ", "120533")]
    [InlineData("\t120533\n", "120533")]
    [InlineData("  AB#120533  ", "120533")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/120533", "120533")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/120533/", "120533")]
    [InlineData("https://dev.azure.com/storefeeder/x/_workitems/edit/120533?triage=true", "120533")]
    [InlineData("https://dev.azure.com/storefeeder/x/_workitems/edit/120533/?a=b", "120533")]
    [InlineData("https://dev.azure.com/storefeeder/90b579d1-fa71-431f-a434-ad9539d18f10/_workitems/edit/120538", "120538")]
    [InlineData("dev.azure.com/storefeeder/x/_workitems/edit/999", "999")]
    public void NormalisesEveryFormWeAcceptFromAHumanOrALink(string input, string expected) =>
        SetStatePlugin.NormaliseId(input).Should().Be(expected);

    [Theory]
    [InlineData("120533")]
    [InlineData("1")]
    [InlineData("999999")]
    public void AcceptsAPositiveId(string input) =>
        SetStatePlugin.IsWorkItemId(input).Should().BeTrue();

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("not-an-id")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12.5")]
    [InlineData("120533x")]
    [InlineData("AB#")]
    [InlineData("--to")]
    public void RejectsAnythingThatIsNotAPositiveId(string input) =>
        SetStatePlugin.IsWorkItemId(input).Should().BeFalse();
}

public class ResolveStateTests
{
    public static IEnumerable<object[]> EveryBugStateInEveryCasing() =>
        from name in Fixtures.BugStateNames
        from variant in new[] { name, name.ToLowerInvariant(), name.ToUpperInvariant(), $"  {name}  " }
        select new object[] { variant, name };

    [Theory]
    [MemberData(nameof(EveryBugStateInEveryCasing))]
    public void ResolvesToTheCanonicalNameWhateverTheCasingOrPadding(string requested, string expected) =>
        SetStatePlugin.ResolveState(requested, Fixtures.BugStates)!.Name.Should().Be(expected);

    /// The process is internally inconsistent about "for" versus "For", so both spellings of
    /// each state must land on the canonical one.
    [Theory]
    [InlineData("Ready for Live", "Ready For Live")]
    [InlineData("Ready For Live", "Ready For Live")]
    [InlineData("Ready for Regression", "Ready For Regression")]
    [InlineData("Ready For Regression", "Ready For Regression")]
    [InlineData("Ready For Development", "Ready for Development")]
    [InlineData("Ready for Development", "Ready for Development")]
    [InlineData("Ready For Testing", "Ready for Testing")]
    [InlineData("Ready for Testing", "Ready for Testing")]
    public void SurvivesTheProcessOwnInconsistentForCapitalisation(string requested, string expected) =>
        SetStatePlugin.ResolveState(requested, Fixtures.BugStates)!.Name.Should().Be(expected);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Nonsense")]
    [InlineData("Code  Review")]
    [InlineData("CodeReview")]
    [InlineData("Review")]
    [InlineData("Don")]
    [InlineData("Done ish")]
    public void ReturnsNullForAnythingThatIsNotAStateName(string requested) =>
        SetStatePlugin.ResolveState(requested, Fixtures.BugStates).Should().BeNull();

    /// The whole reason no state list is hard coded: the three types do not agree.
    public static IEnumerable<object[]> TypeStateMatrix() =>
    [
        ["Bug", "New", true],
        ["Bug", "Code Review", true],
        ["Bug", "Test Planning", true],
        ["Bug", "Testing", true],
        ["Bug", "Failed Testing", true],
        ["Bug", "Ready For Live", true],
        ["Bug", "More Information Required", true],
        ["Bug", "Done", true],
        ["Bug", "Closed", false],
        ["Bug", "Resolved", false],
        ["Product Backlog Item", "New", true],
        ["Product Backlog Item", "Code Review", true],
        ["Product Backlog Item", "Test Planning", true],
        ["Product Backlog Item", "Ready For Live", true],
        ["Product Backlog Item", "Done", true],
        ["Product Backlog Item", "Committed", false],
        ["Feature", "New", true],
        ["Feature", "Awaiting Refinement", true],
        ["Feature", "Ready for Development", true],
        ["Feature", "In Progress", true],
        ["Feature", "Done", true],
        ["Feature", "Removed", true],
        ["Feature", "Code Review", false],
        ["Feature", "Test Planning", false],
        ["Feature", "Testing", false],
        ["Feature", "Failed Testing", false],
        ["Feature", "Ready for Testing", false],
        ["Feature", "Ready For Regression", false],
        ["Feature", "Ready For Live", false],
        ["Feature", "On Hold", false],
        ["Feature", "Awaiting Approval", false],
        ["Feature", "More Information Required", false],
    ];

    [Theory]
    [MemberData(nameof(TypeStateMatrix))]
    public void AStateIsOnlyValidForTheTypesThatActuallyDeclareIt(string type, string state, bool isValid) =>
        (SetStatePlugin.ResolveState(state, Fixtures.StatesFor(type)) is not null)
            .Should().Be(isValid, $"'{state}' on a {type}");
}

public class ParseStatesTests
{
    [Theory]
    [InlineData("Bug", 16)]
    [InlineData("Product Backlog Item", 16)]
    [InlineData("Feature", 6)]
    public void ReadsTheFullListForEachType(string type, int expectedCount) =>
        SetStatePlugin.ParseStates(Fixtures.StatesJsonFor(type))!.Should().HaveCount(expectedCount);

    [Fact]
    public void ReadsCategoryAlongsideName()
    {
        var states = SetStatePlugin.ParseStates(Fixtures.BugStatesJson)!;

        states.Single(state => state.Name == "Done").Category.Should().Be("Completed");
        states.Single(state => state.Name == "New").Category.Should().Be("Proposed");
        states.Single(state => state.Name == "Code Review").Category.Should().Be("InProgress");
        states.Single(state => state.Name == "Removed").Category.Should().Be("Removed");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("}{")]
    [InlineData("")]
    [InlineData("""{"count":0}""")]
    [InlineData("""{"value":[]}""")]
    [InlineData("""{"value":{}}""")]
    [InlineData("""{"value":"a string"}""")]
    [InlineData("""{"value":[{"category":"Proposed"}]}""")]
    public void ReturnsNullWhenThereIsNoUsableStateList(string json) =>
        SetStatePlugin.ParseStates(json).Should().BeNull();

    [Fact]
    public void SkipsANamelessEntryButKeepsTheRest() =>
        SetStatePlugin.ParseStates("""{"value":[{"category":"Proposed"},{"name":"New","category":"Proposed"}]}""")
            !.Should().ContainSingle().Which.Name.Should().Be("New");
}

public class ParseWorkItemTests
{
    [Theory]
    [InlineData("Bug", "SF.Manifests mismatched dapper dto vs select", "New")]
    [InlineData("Product Backlog Item", "Send email through a company identity", "Code Review")]
    [InlineData("Feature", "Some feature", "In Progress")]
    public void ReadsTypeTitleAndState(string type, string title, string state)
    {
        var item = SetStatePlugin.ParseWorkItem(Fixtures.WorkItem(type, title, state))!;

        item.Type.Should().Be(type);
        item.Title.Should().Be(title);
        item.State.Should().Be(state);
    }

    [Theory]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"fields":{"System.State":"New"}}""")]
    [InlineData("""{"fields":{"System.WorkItemType":""}}""")]
    [InlineData("}{")]
    [InlineData("")]
    public void ReturnsNullWhenTypeAndStateCannotBeEstablished(string json) =>
        SetStatePlugin.ParseWorkItem(json).Should().BeNull();

    [Theory]
    [InlineData("Code Review")]
    [InlineData("Done")]
    [InlineData("Ready For Live")]
    public void StateFromResponseReadsTheLandedState(string state) =>
        SetStatePlugin.StateFromResponse(Fixtures.WorkItem("Bug", "t", state)).Should().Be(state);

    [Theory]
    [InlineData("""{"fields":{}}""")]
    [InlineData("""{"id":1}""")]
    [InlineData("nonsense")]
    public void StateFromResponseIsNullWhenAbsent(string json) =>
        SetStatePlugin.StateFromResponse(json).Should().BeNull();
}

public class ApplyAsyncTests
{
    [Theory]
    [InlineData("New", "Code Review", OutcomeKind.Moved)]
    [InlineData("New", "code review", OutcomeKind.Moved)]
    [InlineData("In Progress", "Test Planning", OutcomeKind.Moved)]
    [InlineData("Code Review", "Ready For Live", OutcomeKind.Moved)]
    [InlineData("Code Review", "ready for live", OutcomeKind.Moved)]
    [InlineData("Testing", "Failed Testing", OutcomeKind.Moved)]
    [InlineData("Code Review", "Code Review", OutcomeKind.AlreadyThere)]
    [InlineData("Code Review", "code review", OutcomeKind.AlreadyThere)]
    [InlineData("Code Review", "  CODE REVIEW  ", OutcomeKind.AlreadyThere)]
    [InlineData("Done", "Done", OutcomeKind.AlreadyThere)]
    [InlineData("New", "Nonsense", OutcomeKind.Failed)]
    [InlineData("New", "Closed", OutcomeKind.Failed)]
    public async Task ClassifiesEveryTransitionCorrectly(string current, string requested, OutcomeKind expected)
    {
        var az = FakeAz.WithBug("120533", current);
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], requested, dryRun: false);

        outcomes.Should().ContainSingle();
        outcomes[0].Kind.Should().Be(expected);
    }

    [Theory]
    [InlineData("Code Review", "Code Review")]
    [InlineData("Code Review", "code review")]
    [InlineData("Ready For Live", "ready for live")]
    [InlineData("Ready for Development", "READY FOR DEVELOPMENT")]
    public async Task WritesTheCanonicalStateNameWhateverTheCallerTyped(string canonical, string requested)
    {
        var az = FakeAz.WithBug("120533", "New");
        var plugin = new SetStatePlugin(az);

        await plugin.ApplyAsync(["120533"], requested, dryRun: false);

        var update = az.UpdateCalls.Should().ContainSingle().Subject;
        update.Should().ContainInConsecutiveOrder("--state", canonical);
    }

    [Theory]
    [InlineData("Code Review")]
    [InlineData("code review")]
    [InlineData("  Code Review  ")]
    public async Task WritesNothingWhenTheItemIsAlreadyInThatState(string requested)
    {
        var az = FakeAz.WithBug("120533", "Code Review");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], requested, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.AlreadyThere);
        az.UpdateCalls.Should().BeEmpty("an item already in the target state must not gain a revision");
    }

    [Theory]
    [InlineData("New", "Code Review")]
    [InlineData("In Progress", "Done")]
    public async Task DryRunReportsTheMoveAndWritesNothing(string current, string requested)
    {
        var az = FakeAz.WithBug("120533", current);
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], requested, dryRun: true);

        outcomes[0].Kind.Should().Be(OutcomeKind.WouldMove);
        outcomes[0].FromState.Should().Be(current);
        az.UpdateCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Code Review")]
    [InlineData("Test Planning")]
    [InlineData("Testing")]
    [InlineData("Ready For Live")]
    [InlineData("On Hold")]
    public async Task RefusesAStateAFeatureCannotHaveAndNeverReachesAz(string requested)
    {
        var az = new FakeAz();
        az.Items["120600"] = ("Feature", "a feature", "New");
        az.StatesByType["Feature"] = Fixtures.FeatureStatesJson;
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120600"], requested, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("is not a state a Feature can be in");
        outcomes[0].Message.Should().Contain("Ready for Development", "the valid list is what makes the refusal actionable");
        az.UpdateCalls.Should().BeEmpty("an impossible transition must never reach az");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public async Task FetchesTheStateListOncePerTypeNotOncePerItem(int itemCount)
    {
        var az = new FakeAz();
        az.StatesByType["Bug"] = Fixtures.BugStatesJson;
        var ids = Enumerable.Range(0, itemCount).Select(index => $"12000{index}").ToList();
        foreach (var id in ids)
            az.Items[id] = ("Bug", "a bug", "New");

        var plugin = new SetStatePlugin(az);

        await plugin.ApplyAsync(ids, "Code Review", dryRun: false);

        az.ShowCalls.Should().HaveCount(itemCount);
        az.StateListCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task FetchesTheStateListPerDistinctType()
    {
        var az = new FakeAz();
        az.Items["120533"] = ("Bug", "a bug", "New");
        az.Items["120600"] = ("Feature", "a feature", "New");
        az.StatesByType["Bug"] = Fixtures.BugStatesJson;
        az.StatesByType["Feature"] = Fixtures.FeatureStatesJson;
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533", "120600"], "In Progress", dryRun: false);

        az.StateListCalls.Should().HaveCount(2, "a Bug's states say nothing about a Feature's");
        outcomes.Should().AllSatisfy(outcome => outcome.Kind.Should().Be(OutcomeKind.Moved));
    }

    [Fact]
    public async Task AFeatureIsRefusedEvenWhenABugInTheSameBatchAcceptedTheState()
    {
        var az = new FakeAz();
        az.Items["120533"] = ("Bug", "a bug", "New");
        az.Items["120600"] = ("Feature", "a feature", "New");
        az.StatesByType["Bug"] = Fixtures.BugStatesJson;
        az.StatesByType["Feature"] = Fixtures.FeatureStatesJson;
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533", "120600"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
        outcomes[1].Kind.Should().Be(OutcomeKind.Failed);
        az.UpdateCalls.Should().ContainSingle("only the Bug may be written");
    }

    [Fact]
    public async Task ReportsOnlyTheFirstLineWhenTheWorkItemCannotBeRead()
    {
        var az = new FakeAz();
        az.FailShowFor.Add("999999");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["999999"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Be("TF401232: Work item does not exist");
        az.UpdateCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportsAFailureWhenTheStateListCannotBeRead()
    {
        var az = new FakeAz();
        az.Items["120533"] = ("Bug", "a bug", "New");
        az.FailStatesForType.Add("Bug");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("could not read the states a Bug allows");
        az.UpdateCalls.Should().BeEmpty("nothing may be written on a guess");
    }

    [Theory]
    [InlineData("Awaiting Approval")]
    [InlineData("On Hold")]
    [InlineData("New")]
    public async Task FailsWhenTheUpdateLandsSomewhereElse(string landed)
    {
        var az = FakeAz.WithBug("120533", "New");
        az.ForceLandedState = landed;
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("asked for 'Code Review'");
        outcomes[0].Message.Should().Contain($"reports '{landed}'");
    }

    [Fact]
    public async Task OneBadItemDoesNotStopTheRest()
    {
        var az = new FakeAz();
        az.Items["120533"] = ("Bug", "a bug", "New");
        az.Items["120536"] = ("Bug", "another bug", "New");
        az.StatesByType["Bug"] = Fixtures.BugStatesJson;
        az.FailShowFor.Add("999999");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["999999", "120533", "120536"], "Code Review", dryRun: false);

        outcomes.Should().HaveCount(3);
        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[1].Kind.Should().Be(OutcomeKind.Moved);
        outcomes[2].Kind.Should().Be(OutcomeKind.Moved);
    }

    [Fact]
    public async Task AnEmptyIdListDoesNothingAtAll()
    {
        var az = new FakeAz();
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync([], "Code Review", dryRun: false);

        outcomes.Should().BeEmpty();
        az.Calls.Should().BeEmpty();
    }
}

public class RenderTests
{
    [Theory]
    [InlineData(OutcomeKind.Moved, "AB#120533 | Bug | New -> Code Review | a title")]
    [InlineData(OutcomeKind.WouldMove, "AB#120533 | Bug | would move New -> Code Review | a title")]
    public void RendersATransition(OutcomeKind kind, string expected) =>
        SetStatePlugin.Render(new ItemOutcome("120533", kind, "Bug", "a title", "New", "Code Review"))
            .Should().Be(expected);

    [Fact]
    public void AlreadyThereDoesNotPretendSomethingHappened() =>
        SetStatePlugin.Render(new ItemOutcome("120533", OutcomeKind.AlreadyThere, "Bug", "a title", "Code Review", "Code Review"))
            .Should().Be("AB#120533 | Bug | already Code Review | a title");

    [Fact]
    public void FailedLeadsWithFail() =>
        SetStatePlugin.Render(new ItemOutcome("120533", OutcomeKind.Failed, Message: "nope"))
            .Should().Be("FAIL AB#120533: nope");
}

public class PiiAnswerParsingTests
{
    [Theory]
    [InlineData("yes", "yes")]
    [InlineData("YES", "yes")]
    [InlineData("Yes", "yes")]
    [InlineData("  yes  ", "yes")]
    [InlineData("no", "no")]
    [InlineData("NO", "no")]
    [InlineData("  No ", "no")]
    public void NormalisesAnyCasingOntoWhatThePicklistStores(string typed, string stored)
    {
        var answers = SetStatePlugin.BuildAnswers(typed, null, null, out _);

        answers!.PiiAffected.Should().Be(stored);
    }

    [Theory]
    [InlineData("y")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("maybe")]
    [InlineData("")]
    [InlineData("yes please")]
    public void RefusesAnythingTheStrictPicklistWouldReject(string typed)
    {
        var answers = SetStatePlugin.BuildAnswers(typed, null, null, out var error);

        answers.Should().BeNull();
        error.Should().Contain("--pii");
        error.Should().Contain("no, yes", "the valid list is what makes the refusal actionable");
    }

    [Fact]
    public void ReportsABadPiiAndABadDpiaTogether()
    {
        SetStatePlugin.BuildAnswers("nope", "perhaps", null, out var error);

        error.Should().Contain("--pii");
        error.Should().Contain("--dpia-required");
    }

    [Fact]
    public void RefusesAnEmDashInTheSummary()
    {
        var answers = SetStatePlugin.BuildAnswers("no", null, $"a decision {EmDashGuard.EmDash} made", out var error);

        answers.Should().BeNull();
        error.Should().Contain("em dash");
    }

    [Fact]
    public void ConvertsTheSummaryToHtml()
    {
        var answers = SetStatePlugin.BuildAnswers(null, null, "Stores a customer email.", out _);

        answers!.DpiaDecisionSummary.Should().Contain("<p>").And.Contain("Stores a customer email.");
    }

    [Fact]
    public void NothingSuppliedIsNotAnError()
    {
        var answers = SetStatePlugin.BuildAnswers(null, null, null, out var error);

        answers.Should().NotBeNull();
        answers!.AnyGiven.Should().BeFalse();
        error.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--pii=yes", "--pii", "yes")]
    [InlineData("--dpia-required=no", "--dpia-required", "no")]
    [InlineData("--to=Code Review", "--to", "Code Review")]
    [InlineData("--PII=yes", "--pii", "yes")]
    [InlineData("--dry-run", "--dry-run", null)]
    [InlineData("120533", "120533", null)]
    public void SplitsBothFlagForms(string arg, string expectedFlag, string? expectedValue)
    {
        var (flag, value) = SetStatePlugin.SplitFlag(arg);

        flag.Should().Be(expectedFlag);
        value.Should().Be(expectedValue);
    }
}

public class PiiPreflightTests
{
    public static IEnumerable<object[]> EveryStateThatDemandsPii() =>
        AdoPiiRules.StatesRequiringPii.Select(state => new object[] { state });

    [Theory]
    [MemberData(nameof(EveryStateThatDemandsPii))]
    public async Task RefusesAndWritesNothingWhenTheStateNeedsPiiAndNobodyAnswered(string state)
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], state, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("--pii");
        az.UpdateCalls.Should().BeEmpty("a transition the process will refuse must never reach az");
    }

    [Theory]
    [InlineData("Done")]
    [InlineData("Removed")]
    [InlineData("New")]
    [InlineData("Awaiting Refinement")]
    public async Task AStateThatDoesNotDemandPiiMovesWithoutOne(string state)
    {
        var az = FakeAz.WithPbi("120533", "In Progress");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], state, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
        az.FieldListCalls.Should().BeEmpty("nothing about this transition depends on the PII fields");
    }

    [Fact]
    public async Task AnAnswerAlreadyOnTheItemIsEnough()
    {
        var az = FakeAz.WithPbi("120533", "New", pii: "no");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
        var update = az.UpdateCalls.Should().ContainSingle().Subject;
        update.Should().NotContain("--fields", "the answer is already there, so rewriting it is a revision for nothing");
    }

    [Fact]
    public async Task PiiYesWithoutADpiaAnswerIsRefused()
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers(PiiAffected: "yes"));

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("--dpia-required");
        az.UpdateCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task PiiNoNeedsNoDpiaAnswer()
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers(PiiAffected: "no"));

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
    }

    [Fact]
    public async Task FailedTestingDemandsADpiaAnswerOnlyOncePiiIsYes()
    {
        var withPii = FakeAz.WithPbi("120533", "Testing", pii: "yes");
        var refused = await new SetStatePlugin(withPii).ApplyAsync(["120533"], "Failed Testing", dryRun: false);

        refused[0].Kind.Should().Be(OutcomeKind.Failed);
        refused[0].Message.Should().Contain("--dpia-required");

        var withoutPii = FakeAz.WithPbi("120533", "Testing");
        var allowed = await new SetStatePlugin(withoutPii).ApplyAsync(["120533"], "Failed Testing", dryRun: false);

        allowed[0].Kind.Should().Be(OutcomeKind.Moved, "Failed Testing never demands the PII answer itself");
    }

    [Fact]
    public async Task WritesTheAnswersInTheSamePatchAsTheState()
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers("yes", "yes", "<p>Stores a customer email.</p>"));

        var update = az.UpdateCalls.Should().ContainSingle("one patch, one revision").Subject;
        update.Should().ContainInConsecutiveOrder("--state", "Code Review");
        update.Should().Contain($"{AdoFields.Pbi.PiiAffected.RefName}=yes");
        update.Should().Contain($"{AdoFields.Pbi.DpiaRequired.RefName}=yes");
        update.Should().Contain($"{AdoFields.Pbi.DpiaDecisionSummary.RefName}=<p>Stores a customer email.</p>");
    }

    [Fact]
    public async Task PutsEveryFieldBehindASingleFieldsFlag()
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers("yes", "yes", "<p>x</p>"));

        var update = az.UpdateCalls.Single();
        update.Count(arg => arg == "--fields").Should().Be(1);
    }

    [Fact]
    public async Task ADryRunAnswersNothingAndWritesNothing()
    {
        var az = FakeAz.WithPbi("120533", "New");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: true,
            new PiiAnswers("no"));

        outcomes[0].Kind.Should().Be(OutcomeKind.WouldMove);
        outcomes[0].Message.Should().Contain("pii-affected");
        az.UpdateCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ATypeWithoutThePiiFieldsIsNeverRefusedForThem()
    {
        var az = new FakeAz();
        az.Items["120600"] = ("Feature", "a feature", "New");
        az.StatesByType["Feature"] = Fixtures.FeatureStatesJson;
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120600"], "In Progress", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
        az.UpdateCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task FetchesTheFieldListOncePerTypeNotOncePerItem()
    {
        var az = new FakeAz();
        az.StatesByType["Product Backlog Item"] = Fixtures.PbiStatesJson;
        var ids = new[] { "120001", "120002", "120003" };
        foreach (var id in ids)
        {
            az.Items[id] = ("Product Backlog Item", "a story", "New");
            az.PiiByItem[id] = ("no", "");
        }

        var plugin = new SetStatePlugin(az);

        await plugin.ApplyAsync(ids, "Code Review", dryRun: false);

        az.FieldListCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task AnUnreadableFieldListLetsTheTransitionProceed()
    {
        var az = FakeAz.WithPbi("120533", "New");
        az.FailFieldListForType.Add("Product Backlog Item");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Moved);
    }

    [Fact]
    public async Task AnswersAreStillWrittenWhenTheItemIsAlreadyInTheTargetState()
    {
        var az = FakeAz.WithPbi("120533", "Code Review", pii: "no");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers(PiiAffected: "yes", DpiaRequired: "yes"));

        outcomes[0].Kind.Should().Be(OutcomeKind.AlreadyThere);
        var update = az.UpdateCalls.Should().ContainSingle().Subject;
        update.Should().NotContain("--state", "the state is not changing, so it has no business in the patch");
        update.Should().Contain($"{AdoFields.Pbi.PiiAffected.RefName}=yes");
    }

    [Fact]
    public async Task AddsNoRevisionWhenTheAnswersAlreadyMatch()
    {
        var az = FakeAz.WithPbi("120533", "Code Review", pii: "no");
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false,
            new PiiAnswers(PiiAffected: "no"));

        outcomes[0].Kind.Should().Be(OutcomeKind.AlreadyThere);
        az.UpdateCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAzRefusalAboutPiiSaysWhichFlagsToAdd()
    {
        var az = FakeAz.WithPbi("120533", "New", pii: "no");
        az.FailUpdateWith = $"TF401320: Rule Error: {AdoFields.Pbi.DpiaRequired.Label} is required";
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("--dpia-required");
    }

    [Fact]
    public void AnUnrelatedAzErrorIsLeftAlone() =>
        SetStatePlugin.WithPiiHint("TF401232: Work item does not exist", Fixtures.PbiTypeFields)
            .Should().Be("TF401232: Work item does not exist");

    [Fact]
    public void NoPiiHintOnATypeWithoutTheFields() =>
        SetStatePlugin.WithPiiHint($"Rule Error for field {AdoFields.Pbi.DpiaRequired.Label}", Fixtures.BugTypeFields)
            .Should().NotContain("--pii");
}

public class RuleErrorTranslationTests
{
    [Theory]
    [InlineData("ERROR: TF401320: Rule Error for field Acceptance Criteria. Error code: Required, InvalidEmpty.", "Acceptance Criteria")]
    [InlineData("TF401320: Rule Error for field Environment. Error code: Required", "Environment")]
    [InlineData("Rule Error for field Dpia Required.", "Dpia Required")]
    public void ReadsTheFieldNameAdoNamed(string azError, string expected)
    {
        var ruleError = SetStatePlugin.ReadRuleError(azError);

        ruleError.NamesAField.Should().BeTrue();
        ruleError.FieldName.Should().Be(expected);
    }

    [Theory]
    [InlineData("TF401232: Work item does not exist")]
    [InlineData("")]
    [InlineData("Rule Error for field ")]
    [InlineData("something else entirely")]
    public void SaysItNamedNoFieldWhenItDidNot(string azError) =>
        SetStatePlugin.ReadRuleError(azError).NamesAField.Should().BeFalse();

    [Fact]
    public void OnAPbiAcceptanceCriteriaMeansTheDevResolutionKey()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "ERROR: TF401320: Rule Error for field Acceptance Criteria. Error code: Required, InvalidEmpty.",
            "Product Backlog Item",
            Fixtures.PbiTypeFields);

        explanation.IsEstablished.Should().BeTrue();
        explanation.Text.Should().Contain("Microsoft.VSTS.Common.AcceptanceCriteria");
        explanation.Text.Should().Contain("dev-resolution");
        explanation.Text.Should().Contain("Dev Resolution");
        explanation.Text.Should().NotContain("SFScrum.Testing");
    }

    [Fact]
    public void OnABugTheSameErrorMeansTheAcceptanceCriteriaKey()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "ERROR: TF401320: Rule Error for field Acceptance Criteria. Error code: Required, InvalidEmpty.",
            "Bug",
            Fixtures.BugTypeFields);

        explanation.IsEstablished.Should().BeTrue();
        explanation.Text.Should().Contain("acceptance-criteria");
        explanation.Text.Should().NotContain("dev-resolution");
    }

    [Fact]
    public void OnAPbiTestingIsTheAcceptanceCriteriaKey()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Testing. Error code: Required",
            "Product Backlog Item",
            Fixtures.PbiTypeFields);

        explanation.Text.Should().Contain("SFScrum.Testing");
        explanation.Text.Should().Contain("acceptance-criteria");
    }

    [Fact]
    public void ClaimsNothingWhenTheTypeDeclaresNoSuchField()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Testing. Error code: Required",
            "Bug",
            Fixtures.BugTypeFields);

        explanation.IsEstablished.Should().BeFalse();
        explanation.Text.Should().BeEmpty();
    }

    [Fact]
    public void ClaimsNothingWhenTheFieldListCouldNotBeRead()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Acceptance Criteria. Error code: Required",
            "Product Backlog Item",
            []);

        explanation.IsEstablished.Should().BeFalse();
    }

    [Fact]
    public void ClaimsNothingWhenTheErrorIsNotARuleError() =>
        SetStatePlugin.ExplainRuleError("TF401232: Work item does not exist", "Product Backlog Item", Fixtures.PbiTypeFields)
            .IsEstablished.Should().BeFalse();

    [Fact]
    public void NamesTheReferenceNameButNoKeyWhenGavinHasNone()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Environment. Error code: Required",
            "Product Backlog Item",
            Fixtures.PbiTypeFields);

        explanation.IsEstablished.Should().BeTrue();
        explanation.Text.Should().Contain("Custom.Environment");
        explanation.Text.Should().Contain("no key");
    }

    [Fact]
    public void ReportsBothWhenOneNameCoversTwoFields()
    {
        var ambiguous = new List<AdoTypeField>
        {
            new("Duplicate", "Custom.FirstDuplicate"),
            new("Duplicate", "Custom.SecondDuplicate"),
        };

        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Duplicate. Error code: Required", "Product Backlog Item", ambiguous);

        explanation.Text.Should().Contain("Custom.FirstDuplicate");
        explanation.Text.Should().Contain("Custom.SecondDuplicate");
    }

    [Fact]
    public void AnUnknownWorkItemTypeClaimsNoKey()
    {
        var explanation = SetStatePlugin.ExplainRuleError(
            "Rule Error for field Acceptance Criteria. Error code: Required",
            "Security Defect",
            Fixtures.PbiTypeFields);

        explanation.Text.Should().Contain("no key");
        explanation.Text.Should().NotContain("dev-resolution");
    }

    [Fact]
    public async Task TheFailureMessageCarriesTheTranslation()
    {
        var az = FakeAz.WithPbi("120533", "New", pii: "no");
        az.FailUpdateWith = "ERROR: TF401320: Rule Error for field Acceptance Criteria. Error code: Required, InvalidEmpty.";
        var plugin = new SetStatePlugin(az);

        var outcomes = await plugin.ApplyAsync(["120533"], "Code Review", dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("Rule Error for field Acceptance Criteria");
        outcomes[0].Message.Should().Contain("dev-resolution");
    }
}

internal static class Fixtures
{
    public static string WorkItem(string type, string title, string state, string pii = "", string dpia = "")
    {
        var extra = "";
        if (!string.IsNullOrEmpty(pii))
            extra += $",\n    \"{AdoFields.Pbi.PiiAffected.RefName}\": \"{pii}\"";
        if (!string.IsNullOrEmpty(dpia))
            extra += $",\n    \"{AdoFields.Pbi.DpiaRequired.RefName}\": \"{dpia}\"";

        return $$"""
            {
              "id": 120533,
              "fields": {
                "System.WorkItemType": "{{type}}",
                "System.Title": "{{title}}",
                "System.State": "{{state}}"{{extra}}
              }
            }
            """;
    }

    public static readonly List<AdoTypeField> PbiTypeFields =
    [
        new("Title", "System.Title"),
        new("Acceptance Criteria", "Microsoft.VSTS.Common.AcceptanceCriteria"),
        new("Testing", "SFScrum.Testing"),
        new("Resolution", "Microsoft.VSTS.Common.Resolution"),
        new("Environment", "Custom.Environment"),
        new(AdoFields.Pbi.PiiAffected.Label, AdoFields.Pbi.PiiAffected.RefName),
        new(AdoFields.Pbi.DpiaRequired.Label, AdoFields.Pbi.DpiaRequired.RefName),
    ];

    public static readonly List<AdoTypeField> BugTypeFields =
    [
        new("Title", "System.Title"),
        new("Acceptance Criteria", "Microsoft.VSTS.Common.AcceptanceCriteria"),
        new("Repro Steps", "Microsoft.VSTS.TCM.ReproSteps"),
    ];

    public static readonly List<AdoTypeField> FeatureTypeFields =
    [
        new("Title", "System.Title"),
        new("Acceptance Criteria", "Microsoft.VSTS.Common.AcceptanceCriteria"),
    ];

    public static List<AdoTypeField> TypeFieldsFor(string type) => type switch
    {
        "Product Backlog Item" => PbiTypeFields,
        "Bug" => BugTypeFields,
        _ => FeatureTypeFields,
    };

    public static string TypeFieldsJson(string type)
    {
        var rows = TypeFieldsFor(type)
            .Select(field => $$"""{"name": "{{field.Name}}", "referenceName": "{{field.RefName}}"}""");

        return $$"""
            {
              "count": {{TypeFieldsFor(type).Count}},
              "value": [{{string.Join(",", rows)}}]
            }
            """;
    }

    public static string StatesJsonFor(string type) => type switch
    {
        "Bug" => BugStatesJson,
        "Product Backlog Item" => PbiStatesJson,
        "Feature" => FeatureStatesJson,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "no fixture for this type"),
    };

    public static List<StateOption> StatesFor(string type) =>
        SetStatePlugin.ParseStates(StatesJsonFor(type))!;

    public static List<StateOption> BugStates => StatesFor("Bug");

    public static IEnumerable<string> BugStateNames => BugStates.Select(state => state.Name);

    /// The real sixteen a StoreFeeder Classic Bug allows, captured from the live process.
    public const string BugStatesJson = """
        {
          "count": 16,
          "value": [
            {"category":"Proposed","name":"New"},
            {"category":"Proposed","name":"Awaiting Approval"},
            {"category":"Proposed","name":"Awaiting Refinement"},
            {"category":"Proposed","name":"Ready for Development"},
            {"category":"InProgress","name":"In Progress"},
            {"category":"InProgress","name":"Code Review"},
            {"category":"InProgress","name":"Test Planning"},
            {"category":"InProgress","name":"Ready for Testing"},
            {"category":"InProgress","name":"Testing"},
            {"category":"InProgress","name":"Failed Testing"},
            {"category":"InProgress","name":"Ready For Regression"},
            {"category":"InProgress","name":"Ready For Live"},
            {"category":"InProgress","name":"On Hold"},
            {"category":"InProgress","name":"More Information Required"},
            {"category":"Completed","name":"Done"},
            {"category":"Removed","name":"Removed"}
          ]
        }
        """;

    /// The same sixteen names as a Bug, but the process returns them in a different order,
    /// with Failed Testing fifth rather than tenth.
    public const string PbiStatesJson = """
        {
          "count": 16,
          "value": [
            {"category":"Proposed","name":"New"},
            {"category":"Proposed","name":"Awaiting Approval"},
            {"category":"Proposed","name":"Awaiting Refinement"},
            {"category":"Proposed","name":"Ready for Development"},
            {"category":"InProgress","name":"Failed Testing"},
            {"category":"InProgress","name":"In Progress"},
            {"category":"InProgress","name":"Code Review"},
            {"category":"InProgress","name":"Test Planning"},
            {"category":"InProgress","name":"Ready for Testing"},
            {"category":"InProgress","name":"Testing"},
            {"category":"InProgress","name":"Ready For Regression"},
            {"category":"InProgress","name":"Ready For Live"},
            {"category":"InProgress","name":"On Hold"},
            {"category":"InProgress","name":"More Information Required"},
            {"category":"Completed","name":"Done"},
            {"category":"Removed","name":"Removed"}
          ]
        }
        """;

    /// A Feature allows only these six, which is why no state list may be hard coded.
    public const string FeatureStatesJson = """
        {
          "count": 6,
          "value": [
            {"category":"Proposed","name":"New"},
            {"category":"Proposed","name":"Awaiting Refinement"},
            {"category":"Proposed","name":"Ready for Development"},
            {"category":"InProgress","name":"In Progress"},
            {"category":"Completed","name":"Done"},
            {"category":"Removed","name":"Removed"}
          ]
        }
        """;
}
