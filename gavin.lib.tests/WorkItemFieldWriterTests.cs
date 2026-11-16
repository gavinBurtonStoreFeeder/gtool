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
        var az = new FakeAz(ItemWith());

        var result = await WriteAsync(az, [], TagChange.None);

        result.Ok.Should().BeFalse();
        result.Problem.Should().Be("No fields to write.");
        az.Calls.Should().BeEmpty();
    }

    private const string Psykers = @"StoreFeeder Classic\Psykers";

    private static string ItemWith(string? tags = null)
    {
        var fields = new JsonObject
        {
            ["System.AreaPath"] = "StoreFeeder Classic",
            [Discovery] = "LIVE",
            [Resolution] = "<p>fixed</p>",
        };
        if (tags is not null) fields["System.Tags"] = tags;
        return new JsonObject { ["fields"] = fields }.ToJsonString();
    }

    private static Task<WorkItemWriteResult> WriteAsync(FakeAz az, IReadOnlyList<FieldValue> supplied, TagChange tags) =>
        WorkItemFieldWriter.WriteAsync(
            az.RunAsync, "https://dev.azure.com/storefeeder", "StoreFeeder Classic", "Bug", "1", supplied, tags);

    private static string ValueAt(JsonArray patch, string refName) =>
        patch.Single(operation => operation!["path"]!.GetValue<string>() == $"/fields/{refName}")!["value"]!.GetValue<string>();

    private static JsonNode TagOperationIn(JsonArray patch) =>
        patch.Single(operation => operation!["path"]!.GetValue<string>() == "/fields/System.Tags")!;

    private sealed class FakeAz(string itemJson, string patchStderr = "")
    {
        public List<string[]> Calls { get; } = [];

        public List<JsonArray> Patches { get; } = [];

        public Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] args)
        {
            Calls.Add(args);
            var method = args[Array.IndexOf(args, "--method") + 1];
            var uri = args[Array.IndexOf(args, "--uri") + 1];

            if (method == "PATCH")
            {
                var bodyPath = args[Array.IndexOf(args, "--body") + 1].TrimStart('@');
                Patches.Add(JsonNode.Parse(File.ReadAllText(bodyPath))!.AsArray());
                return Task.FromResult(patchStderr.Length > 0 ? (1, "", patchStderr) : (0, "{}", ""));
            }

            var body = uri.Contains("/workitemtypes/") ? TypeWith((Discovery, null)).ToJsonString() : itemJson;
            return Task.FromResult((0, body, ""));
        }
    }

    [Fact]
    public void AreaPathIsAPlainTextFieldOnEveryWorkItemType()
    {
        foreach (var fields in new[] { AdoFields.Pbi.All, AdoFields.Bug.All, AdoFields.Feature.All })
        {
            var areaPath = AdoFields.Resolve("area-path", fields);
            areaPath.Should().NotBeNull();
            areaPath!.RefName.Should().Be("System.AreaPath");
            areaPath.ExpectedFormat.Should().Be(ExpectedFormat.PlainText);
        }
    }

    [Fact]
    public void AnAreaPathKeepsItsBackslashFromTheFileToThePatch()
    {
        var content = FieldContent.ConvertFile(Psykers + "\r\n", "area-path.txt", AdoFields.Bug.AreaPath.ExpectedFormat);
        var patch = WorkItemFieldWriter.BuildPatch([Supplied(AdoFields.Bug.AreaPath, content)], new Dictionary<string, string>());

        patch.ToJsonString().Should().Contain(@"StoreFeeder Classic\\Psykers");
        ValueAt(JsonNode.Parse(patch.ToJsonString())!.AsArray(), "System.AreaPath").Should().Be(Psykers);
    }

    [Fact]
    public void ThePatchCarriesTheTagsOnlyWhenTheyChanged()
    {
        var unchanged = WorkItemFieldWriter.BuildPatch(
            [Supplied(AdoFields.Bug.AreaPath, Psykers)], new Dictionary<string, string>(),
            WorkItemTags.Merge("Alpha", new TagChange(["alpha"], [])));
        var changed = WorkItemFieldWriter.BuildPatch(
            [Supplied(AdoFields.Bug.AreaPath, Psykers)], new Dictionary<string, string>(),
            WorkItemTags.Merge("Alpha", new TagChange(["Beta"], [])));

        unchanged.Should().HaveCount(1);
        ValueAt(changed, "System.Tags").Should().Be("Alpha; Beta");
    }

    [Fact]
    public async Task TagsAlreadyInPlaceWithNoFieldsWriteNothing()
    {
        var az = new FakeAz(ItemWith("Alpha; Beta"));

        var result = await WriteAsync(az, [], new TagChange(["beta", "ALPHA"], ["Gamma"]));

        result.Ok.Should().BeTrue();
        result.WroteNothing.Should().BeTrue();
        az.Patches.Should().BeEmpty();
        az.Calls.Should().ContainSingle("only the work item itself is read");
    }

    [Fact]
    public async Task AddedTagsAreMergedIntoTheExistingOnesBeforeTheyAreWritten()
    {
        var az = new FakeAz(ItemWith("Alpha; Beta"));

        var result = await WriteAsync(az, [], new TagChange(["beta", "Gamma"], []));

        result.Ok.Should().BeTrue();
        result.WroteNothing.Should().BeFalse();
        result.Tags.Added.Should().Equal("Gamma");
        ValueAt(az.Patches.Single(), "System.Tags").Should().Be("Alpha; Beta; Gamma");
    }

    [Fact]
    public async Task AreaPathAndTagsGoUpInOnePatch()
    {
        var az = new FakeAz(ItemWith());

        var result = await WriteAsync(az, [Supplied(AdoFields.Bug.AreaPath, Psykers)], new TagChange(["Alpha"], []));

        result.Ok.Should().BeTrue();
        var patch = az.Patches.Single();
        ValueAt(patch, "System.AreaPath").Should().Be(Psykers);
        ValueAt(patch, "System.Tags").Should().Be("Alpha");
    }

    [Fact]
    public async Task AFieldIsStillWrittenWhenTheTagsAreAlreadyInPlace()
    {
        var az = new FakeAz(ItemWith("Alpha"));

        var result = await WriteAsync(az, [Supplied(AdoFields.Bug.AreaPath, Psykers)], new TagChange(["alpha"], []));

        result.WroteNothing.Should().BeFalse();
        az.Patches.Single().Should().HaveCount(1);
    }

    [Fact]
    public async Task TagsThatOnlyGrowGoUpAsAnAdd()
    {
        var az = new FakeAz(ItemWith("Alpha"));

        await WriteAsync(az, [], new TagChange(["Beta"], []));

        var operation = TagOperationIn(az.Patches.Single());
        operation["op"]!.GetValue<string>().Should().Be("add");
        operation["value"]!.GetValue<string>().Should().Be("Alpha; Beta");
    }

    [Fact]
    public async Task RemovingATagReplacesTheWholeListSoAdoDropsIt()
    {
        var az = new FakeAz(ItemWith("Alpha; Beta; Gamma"));

        var result = await WriteAsync(az, [], new TagChange(["Delta"], ["gamma"]));

        result.Tags.Removed.Should().Equal("Gamma");
        var operation = TagOperationIn(az.Patches.Single());
        operation["op"]!.GetValue<string>().Should().Be("replace");
        operation["value"]!.GetValue<string>().Should().Be("Alpha; Beta; Delta");
    }

    [Fact]
    public async Task RemovingTheLastTagRemovesTheField()
    {
        var az = new FakeAz(ItemWith("Alpha"));

        var result = await WriteAsync(az, [], new TagChange([], ["ALPHA"]));

        result.Tags.Removed.Should().Equal("Alpha");
        var operation = TagOperationIn(az.Patches.Single());
        operation["op"]!.GetValue<string>().Should().Be("remove");
        operation.AsObject().ContainsKey("value").Should().BeFalse();
    }

    [Fact]
    public async Task AnAreaPathAlreadyInPlaceIsNotSentAndWritesNothing()
    {
        var az = new FakeAz(ItemWith());

        var result = await WriteAsync(az, [Supplied(AdoFields.Bug.AreaPath, "StoreFeeder Classic")], TagChange.None);

        result.Ok.Should().BeTrue();
        result.WroteNothing.Should().BeTrue();
        result.Unchanged.Should().Equal("area-path");
        az.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AFieldAlreadyInPlaceIsLeftOutWhileTheTagChangeStillGoesUp()
    {
        var az = new FakeAz(ItemWith("Alpha"));

        var result = await WriteAsync(az, [Supplied(AdoFields.Bug.AreaPath, "StoreFeeder Classic")], new TagChange(["Beta"], []));

        result.Supplied.Should().BeEmpty();
        result.Unchanged.Should().Equal("area-path");
        az.Patches.Single().Should().ContainSingle()
            .Which!["path"]!.GetValue<string>().Should().Be("/fields/System.Tags");
    }

    [Fact]
    public async Task ARefusalOverAnEmptyDiscoveryAndLiveStatusCarriesAHint()
    {
        var az = new FakeAz(
            ItemWith(),
            "ERROR: TF401320: Rule Error for field Discovery and Live Status. Error code: Required, InvalidEmpty.");

        var result = await WriteAsync(az, [Supplied(AdoFields.Bug.AreaPath, Psykers)], TagChange.None);

        result.Ok.Should().BeFalse();
        result.Problem.Should().StartWith("ERROR: TF401320");
        result.Problem.Should().Contain("discovery-and-live-status.txt");
    }

    [Fact]
    public void ARefusalOverAnyOtherFieldIsLeftAsAdoWroteIt() =>
        WorkItemFieldWriter.ExplainRefusal("TF401320: Rule Error for field Acceptance Criteria.\n")
            .Should().Be("TF401320: Rule Error for field Acceptance Criteria.");
}
