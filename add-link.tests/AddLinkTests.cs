using System.Text.Json;
using FluentAssertions;
using Gavin.Plugins.AddLink;
using Xunit;

namespace AddLink.Tests;

internal static class Fixtures
{
    public static string WorkItem(string id, string type, string title, string? parentId)
    {
        var relations = parentId is null
            ? "[]"
            : $$"""
                [
                    {
                      "attributes": { "isLocked": false, "name": "Parent" },
                      "rel": "System.LinkTypes.Hierarchy-Reverse",
                      "url": "https://dev.azure.com/storefeeder/90b579d1-fa71-431f-a434-ad9539d18f10/_apis/wit/workItems/{{parentId}}"
                    }
                ]
                """;

        return $$"""
            {
              "id": {{id}},
              "fields": {
                "System.WorkItemType": "{{type}}",
                "System.Title": "{{title}}",
                "System.State": "In Progress"
              },
              "relations": {{relations}}
            }
            """;
    }
}

/// Records every az invocation so a test can assert what was NOT called. The refusals are the
/// point of this plugin, and a refusal that quietly writes is the worst bug it could have.
internal sealed class FakeAz : IAzRunner
{
    public List<string[]> Calls { get; } = [];

    /// Mutated by relation add/remove so a read-back reflects what the writes did.
    public Dictionary<string, (string Type, string Title, string? ParentId)> Items { get; } = [];

    public HashSet<string> FailShowFor { get; } = [];
    public HashSet<string> FailAddFor { get; } = [];
    public HashSet<string> FailRemoveFor { get; } = [];

    /// add exits 0 but changes nothing, which is the case the read-back exists to catch.
    public bool SuppressLinkEffect { get; set; }

    public Task<AzResult> RunAsync(params string[] args)
    {
        Calls.Add(args);
        return Task.FromResult(Answer(args));
    }

    private AzResult Answer(string[] args)
    {
        var id = ValueAfter(args, "--id") ?? "";
        var targetId = ValueAfter(args, "--target-id") ?? "";

        if (args.Contains("relation") && args.Contains("add"))
        {
            if (FailAddFor.Contains(targetId))
                return new AzResult(1, "", "TF401232: Work item does not exist\nsecond line");

            if (!SuppressLinkEffect && Items.TryGetValue(targetId, out var child))
                Items[targetId] = (child.Type, child.Title, id);

            return new AzResult(0, "{}", "");
        }

        if (args.Contains("relation") && args.Contains("remove"))
        {
            if (FailRemoveFor.Contains(id))
                return new AzResult(1, "", "VS402323: the link is locked");

            if (Items.TryGetValue(id, out var item))
                Items[id] = (item.Type, item.Title, null);

            return new AzResult(0, "{}", "");
        }

        if (FailShowFor.Contains(id))
            return new AzResult(1, "", "TF401232: Work item does not exist\nsecond line");

        if (!Items.TryGetValue(id, out var found))
            return new AzResult(1, "", $"no fixture work item for {id}");

        return new AzResult(0, Fixtures.WorkItem(id, found.Type, found.Title, found.ParentId), "");
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var index = Array.IndexOf(args, flag);
        return index >= 0 && index < args.Length - 1 ? args[index + 1] : null;
    }

    public IEnumerable<string[]> AddCalls =>
        Calls.Where(call => call.Contains("relation") && call.Contains("add"));

    public IEnumerable<string[]> RemoveCalls =>
        Calls.Where(call => call.Contains("relation") && call.Contains("remove"));

    public IEnumerable<string[]> WriteCalls => AddCalls.Concat(RemoveCalls);

    public static FakeAz With(string parentId, string childId, string? childsExistingParent = null)
    {
        var az = new FakeAz();
        az.Items[parentId] = ("Feature", "the feature", null);
        az.Items[childId] = ("Product Backlog Item", "the story", childsExistingParent);
        return az;
    }
}

public class NormaliseIdTests
{
    [Theory]
    [InlineData("121633", "121633")]
    [InlineData("#121633", "121633")]
    [InlineData("AB#121633", "121633")]
    [InlineData("ab#121633", "121633")]
    [InlineData("  AB#121633  ", "121633")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/121633", "121633")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/121633/", "121633")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/121633?a=b", "121633")]
    public void RecognisesEveryFormAnIdIsWrittenIn(string input, string expected) =>
        AddLinkPlugin.NormaliseId(input).Should().Be(expected);

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("0")]
    [InlineData("-4")]
    public void RejectsWhatIsNotAnId(string input) =>
        AddLinkPlugin.IsWorkItemId(AddLinkPlugin.NormaliseId(input)).Should().BeFalse();
}

public class SplitFlagTests
{
    [Fact]
    public void SplitsTheEqualsForm()
    {
        var (name, value) = AddLinkPlugin.SplitFlag("--parent=121640");
        name.Should().Be("--parent");
        value.Should().Be("121640");
    }

    [Fact]
    public void LeavesTheSpaceSeparatedFormForTheCaller()
    {
        var (name, value) = AddLinkPlugin.SplitFlag("--parent");
        name.Should().Be("--parent");
        value.Should().BeNull();
    }

    [Fact]
    public void KeepsAnEqualsInsideAValue()
    {
        var (name, value) = AddLinkPlugin.SplitFlag("--parent=a=b");
        name.Should().Be("--parent");
        value.Should().Be("a=b");
    }

    [Fact]
    public void DoesNotSplitABareArgument()
    {
        var (name, value) = AddLinkPlugin.SplitFlag("child");
        name.Should().Be("child");
        value.Should().BeNull();
    }
}

public class ParentFromRelationsTests
{
    private static string? ParentOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return AddLinkPlugin.ParentIdFromRelations(doc.RootElement);
    }

    [Fact]
    public void ReadsTheParentIdOutOfTheHierarchyReverseUrl() =>
        ParentOf(Fixtures.WorkItem("121634", "Product Backlog Item", "a story", "121640")).Should().Be("121640");

    [Fact]
    public void ReportsNoParentWhenTheRelationsAreEmpty() =>
        ParentOf(Fixtures.WorkItem("121633", "Product Backlog Item", "a story", null)).Should().BeNull();

    [Fact]
    public void ReportsNoParentWhenThereIsNoRelationsProperty() =>
        ParentOf("""{ "id": 1, "fields": { "System.WorkItemType": "Bug" } }""").Should().BeNull();

    [Fact]
    public void IgnoresRelationsThatAreNotTheParentLink()
    {
        var json = """
            {
              "id": 1,
              "fields": { "System.WorkItemType": "Bug", "System.Title": "a bug" },
              "relations": [
                { "rel": "ArtifactLink", "url": "vstfs:///GitHub/Commit/abc%2fdef" },
                { "rel": "System.LinkTypes.Hierarchy-Forward", "url": "https://dev.azure.com/x/_apis/wit/workItems/999" }
              ]
            }
            """;

        ParentOf(json).Should().BeNull();
    }

    [Fact]
    public void FindsTheParentAmongOtherRelations()
    {
        var json = """
            {
              "id": 1,
              "fields": { "System.WorkItemType": "Bug", "System.Title": "a bug" },
              "relations": [
                { "rel": "ArtifactLink", "url": "vstfs:///GitHub/Commit/abc%2fdef" },
                { "rel": "System.LinkTypes.Hierarchy-Reverse", "url": "https://dev.azure.com/x/_apis/wit/workItems/121640" }
              ]
            }
            """;

        ParentOf(json).Should().Be("121640");
    }

    [Fact]
    public void IgnoresAnArtifactUrlThatDoesNotEndInAnId() =>
        AddLinkPlugin.IdFromUrl("vstfs:///GitHub/Commit/abc%2fdef").Should().BeNull();
}

public class ParseWorkItemTests
{
    [Fact]
    public void ReadsIdTypeTitleAndParent()
    {
        var item = AddLinkPlugin.ParseWorkItem(Fixtures.WorkItem("121634", "Product Backlog Item", "a story", "121640"));

        item.Should().NotBeNull();
        item!.Id.Should().Be("121634");
        item.Type.Should().Be("Product Backlog Item");
        item.Title.Should().Be("a story");
        item.ParentId.Should().Be("121640");
    }

    [Fact]
    public void RefusesJsonWithNoWorkItemType() =>
        AddLinkPlugin.ParseWorkItem("""{ "id": 1, "fields": { "System.Title": "a story" } }""").Should().BeNull();

    [Fact]
    public void RefusesMalformedJson() =>
        AddLinkPlugin.ParseWorkItem("not json at all").Should().BeNull();
}

public class LinkingTests
{
    [Fact]
    public async Task LinksAChildThatHasNoParent()
    {
        var az = FakeAz.With("121640", "121633");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes.Should().HaveCount(1);
        outcomes[0].Kind.Should().Be(OutcomeKind.Linked);
        az.RemoveCalls.Should().BeEmpty();

        var add = az.AddCalls.Should().ContainSingle().Subject;
        add.Should().ContainInOrder("--id", "121640");
        add.Should().ContainInOrder("--relation-type", "child");
        add.Should().ContainInOrder("--target-id", "121633");
    }

    [Fact]
    public async Task LeavesAnAlreadyLinkedChildAlone()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "121640");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.AlreadyLinked);
        az.WriteCalls.Should().BeEmpty("an item already in place must not gain a revision");
    }

    [Fact]
    public async Task RefusesAChildThatBelongsToADifferentParentAndWritesNothing()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "999999");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("AB#999999");
        outcomes[0].Message.Should().Contain("--replace");
        az.WriteCalls.Should().BeEmpty("re-parenting without --replace must write nothing at all");
    }

    [Fact]
    public async Task ReParentsWhenReplaceIsGiven()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "999999");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: true, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Replaced);
        outcomes[0].DisplacedParentId.Should().Be("999999");

        var remove = az.RemoveCalls.Should().ContainSingle().Subject;
        remove.Should().ContainInOrder("--id", "121633");
        remove.Should().ContainInOrder("--relation-type", "parent");
        remove.Should().ContainInOrder("--target-id", "999999");
        remove.Should().Contain("--yes", "az prompts for confirmation on a relation remove");

        az.AddCalls.Should().ContainSingle();
        az.Calls.IndexOf(az.RemoveCalls.First()).Should()
            .BeLessThan(az.Calls.IndexOf(az.AddCalls.First()), "the old parent goes before the new one is added");
    }

    [Fact]
    public async Task DoesNotAddWhenRemovingTheOldParentFails()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "999999");
        az.FailRemoveFor.Add("121633");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: true, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        az.AddCalls.Should().BeEmpty("adding after a failed remove would leave the item with no parent at all");
    }

    [Fact]
    public async Task DryRunWritesNothing()
    {
        var az = FakeAz.With("121640", "121633");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: true);

        outcomes[0].Kind.Should().Be(OutcomeKind.WouldLink);
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task DryRunReportsAReplaceAsAReplace()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "999999");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: true, dryRun: true);

        outcomes[0].Kind.Should().Be(OutcomeKind.WouldReplace);
        outcomes[0].DisplacedParentId.Should().Be("999999");
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task FailsEveryChildWhenTheParentCannotBeRead()
    {
        var az = FakeAz.With("121640", "121633");
        az.FailShowFor.Add("121640");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("121640");
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task FailsAChildThatCannotBeRead()
    {
        var az = FakeAz.With("121640", "121633");
        az.FailShowFor.Add("121633");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task FailsWhenAzSucceedsButTheLinkIsNotThere()
    {
        var az = FakeAz.With("121640", "121633");
        az.SuppressLinkEffect = true;
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: false);

        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[0].Message.Should().Contain("no parent");
    }

    [Fact]
    public async Task CarriesOnToTheNextChildAfterOneFails()
    {
        var az = FakeAz.With("121640", "121633");
        az.Items["121634"] = ("Product Backlog Item", "the other story", "999999");
        var plugin = new AddLinkPlugin(az);

        var outcomes = await plugin.ApplyAsync("121640", ["121634", "121633"], replace: false, dryRun: false);

        outcomes.Should().HaveCount(2);
        outcomes[0].Kind.Should().Be(OutcomeKind.Failed);
        outcomes[1].Kind.Should().Be(OutcomeKind.Linked);
    }

    [Fact]
    public async Task ReadsRelationsWhenItReadsAWorkItem()
    {
        var az = FakeAz.With("121640", "121633");
        var plugin = new AddLinkPlugin(az);

        await plugin.ApplyAsync("121640", ["121633"], replace: false, dryRun: true);

        az.Calls.Should().OnlyContain(call => call.Contains("--expand") && call.Contains("relations"));
    }
}

public class ArgumentTests
{
    [Fact]
    public async Task AcceptsTheEqualsForm()
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent=121640", "--child=121633"]);

        exit.Should().Be(0);
        az.AddCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task AcceptsTheSpaceSeparatedForm()
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent", "121640", "--child", "121633"]);

        exit.Should().Be(0);
        az.AddCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task AcceptsAnAbPrefixedId()
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent=AB#121640", "--child=AB#121633"]);

        exit.Should().Be(0);
        az.AddCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task LinksSeveralChildren()
    {
        var az = FakeAz.With("121640", "121633");
        az.Items["121634"] = ("Product Backlog Item", "the other story", null);

        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent=121640", "--child=121633", "--child=121634"]);

        exit.Should().Be(0);
        az.AddCalls.Should().HaveCount(2);
    }

    [Fact]
    public async Task TreatsARepeatedChildIdOnce()
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent=121640", "--child=121633", "--child=AB#121633"]);

        exit.Should().Be(0);
        az.AddCalls.Should().ContainSingle();
    }

    [Theory]
    [InlineData("--parent=121640 --child=121633")]
    [InlineData("parent --parent=121640 --child=121633")]
    [InlineData("related --parent=121640 --child=121633")]
    [InlineData("child --child=121633")]
    [InlineData("child --parent=121640")]
    [InlineData("child --parent=121640 --child=121640")]
    [InlineData("child --parent=nonsense --child=121633")]
    [InlineData("child --parent=121640 --child=nonsense")]
    [InlineData("child --parent=121640 --child=121633 --nonsense")]
    [InlineData("child --parent=121640 --child=121633 121634")]
    [InlineData("child --parent=121640 --child")]
    public async Task RefusesBadArgumentsWithoutCallingAz(string commandLine)
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync(commandLine.Split(' '));

        exit.Should().Be(1);
        az.Calls.Should().BeEmpty("nothing should reach az when the arguments do not parse");
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task PrintsHelpWithoutCallingAz(string arg)
    {
        var az = FakeAz.With("121640", "121633");
        var exit = await new AddLinkPlugin(az).RunAsync([arg]);

        exit.Should().Be(0);
        az.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ExitsOneWhenAChildFails()
    {
        var az = FakeAz.With("121640", "121633", childsExistingParent: "999999");
        var exit = await new AddLinkPlugin(az).RunAsync(["child", "--parent=121640", "--child=121633"]);

        exit.Should().Be(1);
        az.WriteCalls.Should().BeEmpty();
    }
}

public class RenderTests
{
    [Fact]
    public void NamesBothEndsOfANewLink() =>
        AddLinkPlugin.Render(new LinkOutcome("121633", OutcomeKind.Linked, "Product Backlog Item", "a story"), "121640")
            .Should().Be("AB#121633 | Product Backlog Item | child of AB#121640 | a story");

    [Fact]
    public void NamesBothParentsOnAReplace() =>
        AddLinkPlugin.Render(new LinkOutcome("121633", OutcomeKind.Replaced, "Product Backlog Item", "a story", "999999"), "121640")
            .Should().Be("AB#121633 | Product Backlog Item | moved from AB#999999 to AB#121640 | a story");

    [Fact]
    public void LeadsAFailureWithFail() =>
        AddLinkPlugin.Render(new LinkOutcome("121633", OutcomeKind.Failed, Message: "already a child of AB#999999"), "121640")
            .Should().StartWith("FAIL AB#121633:");
}

public class HelpTextTests
{
    [Fact]
    public void CarriesNoEmDash() =>
        new AddLinkPlugin().HelpText.Should().NotContain("—");

    [Fact]
    public void ShowsTheEqualsFormGavinAskedFor() =>
        new AddLinkPlugin().HelpText.Should().Contain("--parent=<id>").And.Contain("--child=<id>");

    [Fact]
    public void RegistersAsAddLink() =>
        new AddLinkPlugin().Command.Should().Be("add-link");
}
