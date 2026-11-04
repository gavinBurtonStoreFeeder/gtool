using System.Text.Json.Nodes;
using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

public class WorkItemFieldWriterTests
{
    private const string Discovery = "Custom.DiscoveryandLiveStatus";
    private const string Resolution = "Microsoft.VSTS.TCM.SystemInfo";
    private const string ReproSteps = "Microsoft.VSTS.TCM.ReproSteps";
    private const string ValueArea = "Microsoft.VSTS.Common.ValueArea";
    private const string Blog = "SFScrum.Blog";

    private static JsonObject FieldsOf(params (string RefName, JsonNode? Value)[] entries)
    {
        var fields = new JsonObject();
        foreach (var (refName, value) in entries) fields[refName] = value;
        return fields;
    }

    private static FieldValue Supplied(AdoField field, string value) => new(field, value);

    private static JsonObject TypeWith(params (string RefName, string? Default)[] required)
    {
        var entries = new JsonArray();
        foreach (var (refName, declared) in required)
        {
            entries.Add(new JsonObject
            {
                ["alwaysRequired"] = true,
                ["referenceName"] = refName,
                ["defaultValue"] = declared is null ? null : JsonValue.Create(declared),
            });
        }

        entries.Add(new JsonObject
        {
            ["alwaysRequired"] = false,
            ["referenceName"] = "System.Tags",
            ["defaultValue"] = null,
        });
        return new JsonObject { ["fields"] = entries };
    }

    [Fact]
    public void AFieldAbsentFromTheWorkItemIsUnset() =>
        WorkItemFieldWriter.IsUnset(FieldsOf(), Discovery).Should().BeTrue();

    [Fact]
    public void AFieldHoldingAnEmptyStringIsUnset() =>
        WorkItemFieldWriter.IsUnset(FieldsOf((Resolution, JsonValue.Create(""))), Resolution).Should().BeTrue();

    [Fact]
    public void AFieldHoldingFalseIsSet() =>
        WorkItemFieldWriter.IsUnset(FieldsOf((Blog, JsonValue.Create(false))), Blog).Should().BeFalse();

    [Fact]
    public void AreaIsReadBackUnderItsPathRatherThanItsId() =>
        WorkItemFieldWriter.IsUnset(
            FieldsOf(("System.AreaPath", JsonValue.Create("StoreFeeder Classic"))), "System.AreaId")
            .Should().BeFalse();

    [Fact]
    public void IterationIsReadBackUnderItsPathRatherThanItsId() =>
        WorkItemFieldWriter.IsUnset(
            FieldsOf(("System.IterationPath", JsonValue.Create("StoreFeeder Classic"))), "System.IterationId")
            .Should().BeFalse();

    [Fact]
    public void OnlyAlwaysRequiredFieldsAreTreatedAsRequired() =>
        WorkItemFieldWriter.RequiredFields(TypeWith((Discovery, null), (ValueArea, "Business")))
            .Select(field => field.RefName)
            .Should().Equal(Discovery, ValueArea);

    [Fact]
    public void ARequiredFieldCarriesTheDefaultAdoDeclaresForIt() =>
        WorkItemFieldWriter.RequiredFields(TypeWith((ValueArea, "Business")))
            .Single().DeclaredDefault.Should().Be("Business");

    [Fact]
    public void AdosOwnDefaultIsPreferredToAnythingThisToolKnows()
    {
        WorkItemFieldWriter.TryDefaultFor(new RequiredField(Blog, "0"), out var value).Should().BeTrue();
        value.Should().Be("0");
    }

    [Fact]
    public void DiscoveryAndLiveStatusFallsBackToThisToolBecauseAdoDeclaresNoDefault()
    {
        WorkItemFieldWriter.TryDefaultFor(new RequiredField(Discovery, null), out var value).Should().BeTrue();
        value.Should().Be(WorkItemFieldDefaults.DiscoveryAndLiveStatusUnchecked);
    }

    [Fact]
    public void AFreeTextRequiredFieldWithNoDeclaredDefaultHasNone() =>
        WorkItemFieldWriter.TryDefaultFor(new RequiredField(ReproSteps, null), out _).Should().BeFalse();

    [Fact]
    public void AnUnsetRequiredFieldIsPickedUpForFilling() =>
        WorkItemFieldWriter.ToFill(
            FieldsOf((ValueArea, JsonValue.Create("Business"))),
            WorkItemFieldWriter.RequiredFields(TypeWith((Discovery, null), (ValueArea, "Business"))),
            [Supplied(AdoFields.Bug.Resolution, "<p>done</p>")], "Bug")
            .Select(field => field.RefName)
            .Should().Equal(Discovery);

    [Fact]
    public void AFieldTheCallerSuppliedIsNotFilledOverTheTop() =>
        WorkItemFieldWriter.ToFill(
            FieldsOf((Resolution, JsonValue.Create("<p>fixed</p>"))),
            WorkItemFieldWriter.RequiredFields(TypeWith((Discovery, null))),
            [Supplied(AdoFields.Bug.DiscoveryAndLiveStatus, "LIVE")], "Bug")
            .Should().BeEmpty();

    [Fact]
    public void AFieldAlreadyHoldingAValueIsLeftAlone() =>
        WorkItemFieldWriter.ToFill(
            FieldsOf((Discovery, JsonValue.Create("Test Env - Not on LIVE")), (Resolution, JsonValue.Create("<p>fixed</p>"))),
            WorkItemFieldWriter.RequiredFields(TypeWith((Discovery, null))),
            [Supplied(AdoFields.Bug.AcceptanceCriteria, "<p>ac</p>")], "Bug")
            .Should().BeEmpty();

    [Fact]
    public void AnEmptyResolutionIsFilledEvenThoughAdoDoesNotAlwaysRequireIt() =>
        WorkItemFieldWriter.ToFill(
            FieldsOf((Resolution, JsonValue.Create("")), (Discovery, JsonValue.Create("LIVE"))),
            WorkItemFieldWriter.RequiredFields(TypeWith((Discovery, null))),
            [Supplied(AdoFields.Bug.AcceptanceCriteria, "<p>ac</p>")], "Bug")
            .Select(field => field.RefName)
            .Should().Equal(Resolution);

    [Fact]
    public void ResolutionIsNotKeptFilledOnATypeWhoseFormDoesNotCarryIt() =>
        WorkItemFieldWriter.ToFill(
            FieldsOf(),
            WorkItemFieldWriter.RequiredFields(TypeWith((ValueArea, "Business"))),
            [Supplied(AdoFields.Pbi.Description, "<p>d</p>")], "Product Backlog Item")
            .Select(field => field.RefName)
            .Should().NotContain(Resolution);

    [Fact]
    public void ARequiredFreeTextFieldWithNoDefaultIsNamedRatherThanInvented() =>
        WorkItemFieldWriter.WithoutAnyDefault(
            WorkItemFieldWriter.ToFill(
                FieldsOf(),
                WorkItemFieldWriter.RequiredFields(TypeWith((ReproSteps, null), (ValueArea, "Business"))),
                [Supplied(AdoFields.Bug.AcceptanceCriteria, "<p>ac</p>")], "Bug"))
            .Should().Equal(ReproSteps);

    [Fact]
    public void ARequiredFieldTheCallerSuppliedDoesNotBlockTheWrite() =>
        WorkItemFieldWriter.WithoutAnyDefault(
            WorkItemFieldWriter.ToFill(
                FieldsOf(),
                WorkItemFieldWriter.RequiredFields(TypeWith((ReproSteps, null))),
                [Supplied(AdoFields.Bug.Description, "<p>steps</p>")], "Bug"))
            .Should().BeEmpty();

    [Fact]
    public void TheBooleansTakeAdosZeroRatherThanAnythingThisToolInvents()
    {
        var defaults = WorkItemFieldWriter.DefaultsFor(
            WorkItemFieldWriter.ToFill(
                FieldsOf(),
                WorkItemFieldWriter.RequiredFields(TypeWith((Blog, "0"), (ValueArea, "Business"))),
                [Supplied(AdoFields.Bug.AcceptanceCriteria, "<p>ac</p>")], "Bug"));

        defaults[Blog].Should().Be("0");
        defaults[ValueArea].Should().Be("Business");
    }

    [Fact]
    public void ThePatchCarriesTheSuppliedFieldsAndTheFilledOnesInOneDocument()
    {
        var patch = WorkItemFieldWriter.BuildPatch(
            [Supplied(AdoFields.Bug.Resolution, "<p>done</p>")],
            new Dictionary<string, string> { [Discovery] = "LIVE" });

        patch.Should().HaveCount(2);
        patch[0]!["op"]!.GetValue<string>().Should().Be("add");
        patch[0]!["path"]!.GetValue<string>().Should().Be($"/fields/{Resolution}");
        patch[0]!["value"]!.GetValue<string>().Should().Be("<p>done</p>");
        patch[1]!["path"]!.GetValue<string>().Should().Be($"/fields/{Discovery}");
    }

    [Fact]
    public void ThePatchKeepsHtmlExactlyAsGiven()
    {
        var html = "<p>A &amp; B, \"quoted\", <code>x &lt; y</code></p>";
        var patch = WorkItemFieldWriter.BuildPatch(
            [Supplied(AdoFields.Bug.Description, html)], new Dictionary<string, string>());

        JsonNode.Parse(patch.ToJsonString())![0]!["value"]!.GetValue<string>().Should().Be(html);
    }

    [Fact]
    public async Task AWriteWithNoFieldsIsRefusedBeforeAnythingIsRead()
    {
        var result = await WorkItemFieldWriter.WriteAsync(
            "https://dev.azure.com/storefeeder", "StoreFeeder Classic", "Bug", "1", []);

        result.Ok.Should().BeFalse();
        result.Problem.Should().Be("No fields to write.");
    }
}
