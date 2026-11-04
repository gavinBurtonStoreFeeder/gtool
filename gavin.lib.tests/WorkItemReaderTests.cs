using System.Text.Json;
using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

internal sealed class FakeAz
{
    public List<string[]> Calls { get; } = [];

    public Dictionary<string, string> ResponseById { get; } = [];

    public HashSet<string> FailFor { get; } = [];

    public Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        Calls.Add(args);

        var id = ValueAfter(args, "--id") ?? "";

        if (FailFor.Contains(id))
            return Task.FromResult((1, "", "TF401232: Work item does not exist\nsecond line"));

        return Task.FromResult(ResponseById.TryGetValue(id, out var json)
            ? (0, json, "")
            : (1, "", $"no fixture for {id}"));
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var index = Array.IndexOf(args, flag);
        return index >= 0 && index < args.Length - 1 ? args[index + 1] : null;
    }
}

public class ParseArgumentsTests
{
    private static WorkItemReader PbiReader() =>
        new(new FakeAz().RunAsync, "https://dev.azure.com/storefeeder", AdoFields.Pbi.All, "get-pbi");

    [Theory]
    [InlineData("105774", "105774")]
    [InlineData("#105774", "105774")]
    [InlineData("AB#105774", "105774")]
    [InlineData("ab#105774", "105774")]
    [InlineData("  105774  ", "105774")]
    public void AcceptsEveryIdFormAHumanTypes(string typed, string expected)
    {
        var request = PbiReader().ParseArguments([typed]);

        request.Kind.Should().Be(ReadRequestKind.Read);
        request.WorkItemIds.Should().ContainSingle().Which.Should().Be(expected);
    }

    [Fact]
    public void ReadsManyIdsAtOnce() =>
        PbiReader().ParseArguments(["105774", "113229", "117386"])
            .WorkItemIds.Should().HaveCount(3);

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public void AsksForHelpRatherThanReporting(string arg) =>
        PbiReader().ParseArguments([arg]).Kind.Should().Be(ReadRequestKind.ShowHelp);

    [Fact]
    public void RejectsWithAUsageLineWhenNoIdIsGiven()
    {
        var request = PbiReader().ParseArguments([]);

        request.Kind.Should().Be(ReadRequestKind.Rejected);
        request.Rejection.Should().Contain("gavin get-pbi");
    }

    [Theory]
    [InlineData("not-an-id")]
    [InlineData("12.5")]
    [InlineData("105774x")]
    public void RejectsSomethingThatIsNotAnId(string arg)
    {
        var request = PbiReader().ParseArguments([arg]);

        request.Kind.Should().Be(ReadRequestKind.Rejected);
        request.Rejection.Should().Contain(arg);
    }

    [Fact]
    public void ResolvesAFieldKey()
    {
        var request = PbiReader().ParseArguments(["105774", "--field", "acceptance-criteria"]);

        request.Kind.Should().Be(ReadRequestKind.Read);
        request.RequestedField!.RefName.Should().Be("SFScrum.Testing");
    }

    [Fact]
    public void ResolvesAReferenceNameToItsTrueMeaning()
    {
        var request = PbiReader().ParseArguments(["105774", "--field", "Microsoft.VSTS.Common.AcceptanceCriteria"]);

        request.RequestedField!.Key.Should().Be("dev-resolution");
        request.RequestedField.Label.Should().Be("Dev Resolution");
    }

    [Fact]
    public void RejectsAnUnknownFieldWithTheValidKeys()
    {
        var request = PbiReader().ParseArguments(["105774", "--field", "nonsense"]);

        request.Kind.Should().Be(ReadRequestKind.Rejected);
        request.Rejection.Should().Contain("acceptance-criteria");
    }

    [Fact]
    public void RejectsAFieldFlagWithNothingAfterIt() =>
        PbiReader().ParseArguments(["105774", "--field"]).Kind.Should().Be(ReadRequestKind.Rejected);

    [Fact]
    public void ABugHasNoDevResolutionKey()
    {
        var bugReader = new WorkItemReader(new FakeAz().RunAsync, "org", AdoFields.Bug.All, "get-bug");

        bugReader.ParseArguments(["120351", "--field", "dev-resolution"])
            .Kind.Should().Be(ReadRequestKind.Rejected);
    }

    [Fact]
    public void AFeatureHasNoTestingCriteriaKey()
    {
        var featureReader = new WorkItemReader(new FakeAz().RunAsync, "org", AdoFields.Feature.All, "get-feature");

        featureReader.ParseArguments(["118537", "--field", "testing-criteria"])
            .Kind.Should().Be(ReadRequestKind.Rejected);
    }

    [Fact]
    public void PicksUpEveryOutputFlag()
    {
        var request = PbiReader().ParseArguments(["105774", "--list-fields", "--json"]);

        request.ListFields.Should().BeTrue();
        request.RawJson.Should().BeTrue();
    }
}

public class RenderTests
{
    private static JsonElement Fields(string json) =>
        JsonDocument.Parse(json).RootElement.GetProperty("fields");

    private static JsonElement Root(string json) =>
        JsonDocument.Parse(json).RootElement;

    [Fact]
    public void SummaryCarriesEveryHeadlineFact()
    {
        var summary = WorkItemReader.RenderSummary("105774", Root(Fixtures.FullItem), Fields(Fixtures.FullItem));

        summary.Should().Contain("AB#105774");
        summary.Should().Contain("Product Backlog Item");
        summary.Should().Contain("Send email through a company identity");
        summary.Should().Contain("state=Code Review");
        summary.Should().Contain("assignedTo=Gavin Burton");
        summary.Should().Contain("tags=sfclassic");
        summary.Should().Contain("parent=AB#118537");
    }

    [Fact]
    public void SummaryFallsBackRatherThanPrintingBlanks()
    {
        var summary = WorkItemReader.RenderSummary("1", Root(Fixtures.BareItem), Fields(Fixtures.BareItem));

        summary.Should().Contain("(no title)");
        summary.Should().Contain("assignedTo=UNASSIGNED");
        summary.Should().Contain("blocked=no");
    }

    [Fact]
    public void SummaryOmitsTagsAndParentWhenThereAreNone()
    {
        var summary = WorkItemReader.RenderSummary("1", Root(Fixtures.BareItem), Fields(Fixtures.BareItem));

        summary.Should().NotContain("tags=");
        summary.Should().NotContain("parent=");
    }

    [Fact]
    public void AnIdentityFieldRendersItsDisplayName() =>
        WorkItemReader.FieldText(Fields(Fixtures.FullItem), "System.AssignedTo").Should().Be("Gavin Burton");

    [Fact]
    public void AnAbsentFieldIsEmptyRatherThanThrowing() =>
        WorkItemReader.FieldText(Fields(Fixtures.BareItem), "System.Tags").Should().BeEmpty();

    [Fact]
    public void TheParentIsReadFromTheReverseHierarchyLink() =>
        WorkItemReader.ParentId(Root(Fixtures.FullItem)).Should().Be("118537");

    [Fact]
    public void AnArtifactLinkIsNotMistakenForAParent() =>
        WorkItemReader.ParentId(Root(Fixtures.ArtifactLinkOnly)).Should().BeNull();

    [Fact]
    public void NoRelationsMeansNoParent() =>
        WorkItemReader.ParentId(Root(Fixtures.BareItem)).Should().BeNull();

    [Fact]
    public void AFieldThatIsSetPrintsItsValue()
    {
        var rendered = WorkItemReader.RenderField("105774", AdoFields.Pbi.AcceptanceCriteria, Fields(Fixtures.FullItem));

        rendered.Should().Contain("key: acceptance-criteria");
        rendered.Should().Contain("ADO ref: SFScrum.Testing");
        rendered.Should().Contain("GIVEN a user");
    }

    [Fact]
    public void AFieldThatIsNotSetSaysSo() =>
        WorkItemReader.RenderField("1", AdoFields.Pbi.TestingCriteria, Fields(Fixtures.BareItem))
            .Should().Contain("(not set)");

    [Fact]
    public void AMisleadingReferenceNameCarriesItsWarning() =>
        WorkItemReader.RenderField("105774", AdoFields.Pbi.DevResolution, Fields(Fixtures.FullItem))
            .Should().Contain("NOTE:");

    [Fact]
    public void TheFieldListSaysWhichAreSet()
    {
        var listed = WorkItemReader.RenderFieldList("105774", AdoFields.Pbi.All, Fields(Fixtures.FullItem));

        listed.Should().Contain("acceptance-criteria -> Acceptance Criteria [SFScrum.Testing] set");
        listed.Should().Contain("testing-criteria -> Testing Criteria [Custom.TestingCriteria] not set");
    }

    [Fact]
    public void TheFieldListCoversEveryKeyForTheType()
    {
        var listed = WorkItemReader.RenderFieldList("105774", AdoFields.Pbi.All, Fields(Fixtures.FullItem));

        foreach (var field in AdoFields.Pbi.All)
            listed.Should().Contain(field.Key);
    }

    [Fact]
    public void ABugListsItsOwnFieldsNotAPbis()
    {
        var listed = WorkItemReader.RenderFieldList("120351", AdoFields.Bug.All, Fields(Fixtures.BareItem));

        listed.Should().Contain("Microsoft.VSTS.TCM.ReproSteps");
        listed.Should().NotContain("dev-resolution");
    }

    [Fact]
    public void ABugsResolutionIsTheFieldTheFormShows()
    {
        var listed = WorkItemReader.RenderFieldList("120351", AdoFields.Bug.All, Fields(Fixtures.BareItem));

        listed.Should().Contain("resolution -> Resolution [Microsoft.VSTS.TCM.SystemInfo]");
        listed.Should().NotContain("proposed-solution");
    }
}

public class ReadingTests
{
    [Fact]
    public async Task ReadsEachRequestedItem()
    {
        var az = new FakeAz();
        az.ResponseById["105774"] = Fixtures.FullItem;
        az.ResponseById["113229"] = Fixtures.FullItem;
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        var exitCode = await reader.RunAsync(["105774", "113229"], "help");

        exitCode.Should().Be(0);
        az.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task AFailedItemDoesNotStopTheRestButFailsTheRun()
    {
        var az = new FakeAz();
        az.FailFor.Add("999999");
        az.ResponseById["105774"] = Fixtures.FullItem;
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        var exitCode = await reader.RunAsync(["999999", "105774"], "help");

        exitCode.Should().Be(1);
        az.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task RejectedArgumentsNeverReachAz()
    {
        var az = new FakeAz();
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        var exitCode = await reader.RunAsync(["--field", "nonsense", "105774"], "help");

        exitCode.Should().Be(1);
        az.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task HelpNeverReachesAz()
    {
        var az = new FakeAz();
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        var exitCode = await reader.RunAsync(["help"], "the help text");

        exitCode.Should().Be(0);
        az.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task UnparseableJsonIsAFailureNotACrash()
    {
        var az = new FakeAz();
        az.ResponseById["105774"] = "{ not json";
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        (await reader.RunAsync(["105774"], "help")).Should().Be(1);
    }

    [Fact]
    public async Task AResponseWithNoFieldsIsAFailure()
    {
        var az = new FakeAz();
        az.ResponseById["105774"] = """{"id":105774}""";
        var reader = new WorkItemReader(az.RunAsync, "org", AdoFields.Pbi.All, "get-pbi");

        (await reader.RunAsync(["105774"], "help")).Should().Be(1);
    }
}

internal static class Fixtures
{
    public const string FullItem = """
        {
          "id": 105774,
          "fields": {
            "System.WorkItemType": "Product Backlog Item",
            "System.Title": "Send email through a company identity",
            "System.State": "Code Review",
            "System.Reason": "Moved to state Code Review",
            "System.AssignedTo": { "displayName": "Gavin Burton", "uniqueName": "gavin.burton@storefeeder.com" },
            "System.IterationPath": "StoreFeeder Classic\\Sprint 42",
            "System.ChangedDate": "2026-09-11T10:15:00Z",
            "System.ChangedBy": { "displayName": "Gavin Burton" },
            "System.Tags": "sfclassic; backend",
            "SFScrum.Testing": "GIVEN a user WHEN they send THEN it arrives",
            "Microsoft.VSTS.Common.AcceptanceCriteria": "We changed the sender."
          },
          "relations": [
            { "rel": "ArtifactLink", "url": "vstfs:///Git/PullRequestId/abc" },
            { "rel": "System.LinkTypes.Hierarchy-Reverse", "url": "https://dev.azure.com/storefeeder/_apis/wit/workItems/118537" }
          ]
        }
        """;

    public const string BareItem = """
        {
          "id": 1,
          "fields": {
            "System.WorkItemType": "Product Backlog Item",
            "System.State": "New"
          }
        }
        """;

    public const string ArtifactLinkOnly = """
        {
          "id": 2,
          "fields": { "System.WorkItemType": "Bug", "System.State": "New" },
          "relations": [
            { "rel": "ArtifactLink", "url": "vstfs:///Git/PullRequestId/abc" }
          ]
        }
        """;
}
