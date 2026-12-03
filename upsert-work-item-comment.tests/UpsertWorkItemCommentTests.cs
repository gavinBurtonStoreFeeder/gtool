using System.Text.Json;
using FluentAssertions;
using Gavin.Plugins.UpsertWorkItemComment;
using Xunit;

namespace UpsertWorkItemComment.Tests;

internal sealed class FakeAz : IAzRunner
{
    public List<string[]> Calls { get; } = [];

    public List<string> Bodies { get; } = [];

    public Dictionary<string, (string Type, string Title)> Items { get; } = [];

    public Dictionary<string, (long Id, int Version, string WorkItemId)> Comments { get; } = [];

    public HashSet<string> FailShowFor { get; } = [];

    public HashSet<string> FailCommentReadFor { get; } = [];

    public bool FailWrite { get; set; }

    public string? WriteResponseOverride { get; set; }

    public int? ForceLandedVersion { get; set; }

    public Task<AzResult> RunAsync(params string[] args)
    {
        Calls.Add(args);
        return Task.FromResult(Answer(args, null));
    }

    public Task<AzResult> RunWithBodyAsync(string jsonBody, params string[] args)
    {
        Calls.Add(args);
        Bodies.Add(jsonBody);
        return Task.FromResult(Answer(args, jsonBody));
    }

    private AzResult Answer(string[] args, string? body)
    {
        if (body is not null)
        {
            if (FailWrite)
                return new AzResult(1, "", "TF401232: something went wrong\nsecond line");

            if (WriteResponseOverride is not null)
                return new AzResult(0, WriteResponseOverride, "");

            var workItemId = RouteParameter(args, "workItemId");
            var existingId = RouteParameter(args, "commentId");
            var isUpdate = existingId.Length > 0;
            var id = isUpdate ? long.Parse(existingId) : 999000L;
            var version = ForceLandedVersion
                ?? (isUpdate && Comments.TryGetValue(existingId, out var known) ? known.Version + 1 : 1);

            return new AzResult(0, Fixtures.Comment(id, version, workItemId), "");
        }

        if (args.Contains("comments"))
        {
            var commentId = RouteParameter(args, "commentId");

            if (FailCommentReadFor.Contains(commentId))
                return new AzResult(1, "", "TF401232: comment does not exist\nsecond line");

            if (!Comments.TryGetValue(commentId, out var comment))
                return new AzResult(1, "", $"no fixture comment for {commentId}");

            return new AzResult(0, Fixtures.Comment(comment.Id, comment.Version, comment.WorkItemId), "");
        }

        var id2 = ValueAfter(args, "--id") ?? "";

        if (FailShowFor.Contains(id2))
            return new AzResult(1, "", "TF401232: Work item does not exist\nsecond line of the error");

        if (!Items.TryGetValue(id2, out var item))
            return new AzResult(1, "", $"no fixture work item for {id2}");

        return new AzResult(0, Fixtures.WorkItem(item.Type, item.Title), "");
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var index = Array.IndexOf(args, flag);
        return index >= 0 && index < args.Length - 1 ? args[index + 1] : null;
    }

    private static string RouteParameter(string[] args, string name)
    {
        var prefix = $"{name}=";
        var arg = args.FirstOrDefault(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        return arg is null ? "" : arg[prefix.Length..];
    }

    public IEnumerable<string[]> ShowCalls =>
        Calls.Where(call => call.Contains("work-item") && call.Contains("show"));

    public IEnumerable<string[]> WriteCalls =>
        Calls.Where(call => call.Contains("--http-method")
            && (Method(call) == "POST" || Method(call) == "PATCH"));

    public IEnumerable<string[]> PostCalls =>
        Calls.Where(call => Method(call) == "POST");

    public IEnumerable<string[]> PatchCalls =>
        Calls.Where(call => Method(call) == "PATCH");

    public IEnumerable<string[]> CommentReadCalls =>
        Calls.Where(call => Method(call) == "GET" && call.Contains("comments"));

    private static string Method(string[] call) => ValueAfter(call, "--http-method") ?? "";

    public static FakeAz WithBug(string id) =>
        WithItem(id, "Bug", "a bug");

    public static FakeAz WithItem(string id, string type, string title)
    {
        var az = new FakeAz();
        az.Items[id] = (type, title);
        return az;
    }
}

public class NormaliseIdTests
{
    [Theory]
    [InlineData("124442", "124442")]
    [InlineData("AB#124442", "124442")]
    [InlineData("ab#124442", "124442")]
    [InlineData("Ab#124442", "124442")]
    [InlineData("#124442", "124442")]
    [InlineData("  124442  ", "124442")]
    [InlineData("\t124442\n", "124442")]
    [InlineData("  AB#124442  ", "124442")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/124442", "124442")]
    [InlineData("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/124442/", "124442")]
    [InlineData("https://dev.azure.com/storefeeder/x/_workitems/edit/124442?triage=true", "124442")]
    [InlineData("https://dev.azure.com/storefeeder/x/_workitems/edit/124442/?a=b", "124442")]
    [InlineData("https://dev.azure.com/storefeeder/90b579d1-fa71-431f-a434-ad9539d18f10/_workitems/edit/124442", "124442")]
    public void NormalisesEveryFormWeAcceptFromAHumanOrALink(string input, string expected) =>
        UpsertWorkItemCommentPlugin.NormaliseId(input).Should().Be(expected);

    [Theory]
    [InlineData("124442")]
    [InlineData("1")]
    [InlineData("27054693")]
    public void AcceptsAPositiveId(string input) =>
        UpsertWorkItemCommentPlugin.IsPositiveId(input).Should().BeTrue();

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("not-an-id")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12.5")]
    [InlineData("124442x")]
    [InlineData("AB#")]
    [InlineData("--dry-run")]
    public void RejectsAnythingThatIsNotAPositiveId(string input) =>
        UpsertWorkItemCommentPlugin.IsPositiveId(input).Should().BeFalse();
}

public class BuildJsonBodyTests
{
    [Theory]
    [InlineData("<p>plain</p>")]
    [InlineData("""<p class="x">quotes "inside" it</p>""")]
    [InlineData("<p>line one</p>\n<p>line two</p>")]
    [InlineData("<p>a backslash \\ and a tab \t</p>")]
    [InlineData("<p>unicode: café naïve</p>")]
    [InlineData("<p>an ampersand &amp; an angle &lt;</p>")]
    public void RoundTripsAnyHtmlThroughValidJson(string html)
    {
        var json = UpsertWorkItemCommentPlugin.BuildJsonBody(html);

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("text").GetString().Should().Be(html);
    }

    [Fact]
    public void PutsTheHtmlUnderTextAndNothingElse()
    {
        var json = UpsertWorkItemCommentPlugin.BuildJsonBody("<p>hi</p>");

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.EnumerateObject().Select(property => property.Name).Should().Equal("text");
    }
}

public class BodyPipelineTests
{
    private static readonly Gavin.Sdk.ModelName Model = Gavin.Sdk.ModelName.Parse("claude-opus-5-5").Model!;

    [Theory]
    [InlineData("a plain body")]
    [InlineData("## A heading\n\nsome prose")]
    public void SignsABodyThatIsNotAlreadySigned(string markdown) =>
        UpsertWorkItemCommentPlugin.SignAndConvert(markdown, Model).Should().Contain("Gavin, via claude-opus-5-5");

    [Theory]
    [InlineData("a body\n\n- Gavin, via claude-opus-5-5")]
    [InlineData("a body\n\n- Gavin, via claude-opus-5-5\n")]
    [InlineData("a body\n\n-- Gavin, via claude-opus-5-5\n")]
    public void DoesNotSignTwice(string markdown)
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert(markdown, Model);

        CountOccurrences(html, "Gavin, via ").Should().Be(1);
    }

    [Fact]
    public void ABodySignedWithAnotherModelIsKeptAndStillRendersAsAParagraph()
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert("a body\n\n- Gavin, via gpt-6\n", Model);

        html.Should().Contain("<p>- Gavin, via gpt-6</p>");
        html.Should().NotContain("claude-opus-5-5");
        CountOccurrences(html, "Gavin, via ").Should().Be(1);
    }

    [Fact]
    public void RendersTheSignOffAsAParagraphNotABulletList()
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert("a body", Model);

        html.Should().Contain("<p>- Gavin, via claude-opus-5-5</p>");
        html.Should().NotContain("<li>- Gavin");
        html.Should().NotContain("<li>Gavin, via claude-opus-5-5</li>");
    }

    [Fact]
    public void ConvertsMarkdownToHtml()
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert("## Heading\n\nsome **bold** prose", Model);

        html.Should().Contain("<h2");
        html.Should().Contain("<strong>bold</strong>");
    }

    [Fact]
    public void PassesRawHtmlStraightThroughSoAnHtmlBodyNeedsNoSeparateMode()
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert("""<div class="x"><p>already html</p></div>""", Model);

        html.Should().Contain("""<div class="x"><p>already html</p></div>""");
    }

    [Fact]
    public void KeepsAGenuineBulletListABulletList()
    {
        var html = UpsertWorkItemCommentPlugin.SignAndConvert("- first\n- second", Model);

        html.Should().Contain("<li>first</li>");
        html.Should().Contain("<li>second</li>");
    }

    [Theory]
    [InlineData("a body with an em dash — here")]
    [InlineData("—")]
    [InlineData("## Heading — subtitle")]
    public void DetectsAnEmDashAnywhereInTheBody(string markdown) =>
        UpsertWorkItemCommentPlugin.ContainsEmDash(markdown).Should().BeTrue();

    [Theory]
    [InlineData("a body with a plain hyphen - here")]
    [InlineData("an en dash – is not an em dash")]
    [InlineData("a range 1-2")]
    [InlineData("")]
    public void LeavesEverythingThatIsNotAnEmDashAlone(string markdown) =>
        UpsertWorkItemCommentPlugin.ContainsEmDash(markdown).Should().BeFalse();

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = haystack.IndexOf(needle, StringComparison.Ordinal);

        while (index >= 0)
        {
            count++;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }
}

public class ModelArgumentTests : IDisposable
{
    private readonly List<string> _files = [];

    private string BodyFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wic-test-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, content);
        _files.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var file in _files)
            File.Delete(file);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("model=", false)]
    [InlineData("model=   ", false)]
    [InlineData("model=claude\u2014opus", false)]
    [InlineData("model=123456789012345678901", false)]
    [InlineData(null, true)]
    [InlineData("model=123456789012345678901", true)]
    public async Task AMissingOrInvalidModelIsRefusedBeforeAnyAzCall(string? modelArg, bool dryRun)
    {
        var az = new FakeAz();
        az.Items["124442"] = ("Bug", "A bug");
        var plugin = new UpsertWorkItemCommentPlugin(az);
        var args = new List<string> { "124442", $"body={BodyFile("a body")}" };
        if (modelArg is not null)
            args.Add(modelArg);
        if (dryRun)
            args.Add("--dry-run");

        var exit = await plugin.RunAsync(args.ToArray());

        exit.Should().Be(1);
        az.Calls.Should().BeEmpty();
        az.Bodies.Should().BeEmpty();
    }

    [Fact]
    public async Task AValidModelSignsTheCommentThatIsWritten()
    {
        var az = new FakeAz();
        az.Items["124442"] = ("Bug", "A bug");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var exit = await plugin.RunAsync(["124442", $"body={BodyFile("a body")}", "model=claude-opus-5-5"]);

        exit.Should().Be(0);
        az.Bodies.Should().ContainSingle().Which.Should().Contain("- Gavin, via claude-opus-5-5");
    }

    [Fact]
    public async Task ADryRunPrintsTheHtmlSignedWithTheModel()
    {
        var az = new FakeAz();
        az.Items["124442"] = ("Bug", "A bug");
        var plugin = new UpsertWorkItemCommentPlugin(az);
        var original = Console.Out;
        using var captured = new StringWriter();
        Console.SetOut(captured);

        try
        {
            await plugin.RunAsync(["124442", $"body={BodyFile("a body")}", "model=claude-opus-5-5", "--dry-run"]);
        }
        finally
        {
            Console.SetOut(original);
        }

        captured.ToString().Should().Contain("<p>- Gavin, via claude-opus-5-5</p>");
        az.Bodies.Should().BeEmpty();
    }

    [Fact]
    public void TheHelpDocumentsModel()
    {
        new UpsertWorkItemCommentPlugin(new FakeAz()).HelpText.Should().Contain("model=<model>");
    }
}

public class ParseCommentTests
{
    [Theory]
    [InlineData(27054693L, 1, "124442")]
    [InlineData(27054693L, 2, "124442")]
    [InlineData(1L, 99, "999")]
    public void ReadsIdVersionAndWorkItem(long id, int version, string workItemId)
    {
        var comment = UpsertWorkItemCommentPlugin.ParseComment(Fixtures.Comment(id, version, workItemId))!;

        comment.Id.Should().Be(id);
        comment.Version.Should().Be(version);
        comment.WorkItemId.Should().Be(workItemId);
    }

    [Fact]
    public void DefaultsVersionToZeroWhenAbsent() =>
        UpsertWorkItemCommentPlugin.ParseComment("""{"id":5,"workItemId":1}""")!.Version.Should().Be(0);

    [Theory]
    [InlineData("""{"version":1}""")]
    [InlineData("""{"id":0,"version":1}""")]
    [InlineData("""{"id":-3,"version":1}""")]
    [InlineData("""{"id":"not a number"}""")]
    [InlineData("""[{"id":5}]""")]
    [InlineData("}{")]
    [InlineData("")]
    public void ReturnsNullWithoutAUsableId(string json) =>
        UpsertWorkItemCommentPlugin.ParseComment(json).Should().BeNull();
}

public class ParseWorkItemTests
{
    [Theory]
    [InlineData("Bug", "Etsy Order Values Imported Not Correct.")]
    [InlineData("Product Backlog Item", "Send email through a company identity")]
    [InlineData("Feature", "Some feature")]
    public void ReadsTypeAndTitle(string type, string title)
    {
        var item = UpsertWorkItemCommentPlugin.ParseWorkItem(Fixtures.WorkItem(type, title))!;

        item.Type.Should().Be(type);
        item.Title.Should().Be(title);
    }

    [Theory]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"fields":{"System.Title":"t"}}""")]
    [InlineData("""{"fields":{"System.WorkItemType":""}}""")]
    [InlineData("}{")]
    [InlineData("")]
    public void ReturnsNullWhenTypeCannotBeEstablished(string json) =>
        UpsertWorkItemCommentPlugin.ParseWorkItem(json).Should().BeNull();
}

public class CreateTests
{
    [Theory]
    [InlineData("Bug", "a bug")]
    [InlineData("Product Backlog Item", "a story")]
    [InlineData("Feature", "a feature")]
    public async Task AddsACommentToAnyWorkItemType(string type, string title)
    {
        var az = FakeAz.WithItem("124442", type, title);
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>hello</p>", null, dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Created);
        outcome.Type.Should().Be(type);
        outcome.Title.Should().Be(title);
        az.PostCalls.Should().ContainSingle();
        az.PatchCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task SendsTheHtmlAsTheRequestBody()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        await plugin.ApplyAsync("124442", "<p>the body</p>", null, dryRun: false);

        using var doc = JsonDocument.Parse(az.Bodies.Should().ContainSingle().Subject);
        doc.RootElement.GetProperty("text").GetString().Should().Be("<p>the body</p>");
    }

    [Fact]
    public async Task RoutesToTheCommentsResourceForTheRightWorkItem()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        var post = az.PostCalls.Should().ContainSingle().Subject;
        post.Should().ContainInConsecutiveOrder("--area", "wit");
        post.Should().ContainInConsecutiveOrder("--resource", "comments");
        post.Should().Contain("workItemId=124442");
        post.Should().Contain("project=StoreFeeder Classic");
    }

    [Fact]
    public async Task UsesTheApiVersionAzCanActuallyParse()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        var post = az.PostCalls.Should().ContainSingle().Subject;
        post.Should().ContainInConsecutiveOrder("--api-version", "7.1-preview");
    }

    [Fact]
    public async Task CarriesNoCommentIdWhenCreating()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        var post = az.PostCalls.Should().ContainSingle().Subject;
        post.Should().NotContain(arg => arg.StartsWith("commentId=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReportsTheNewCommentIdAndAWorkingUrl()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        outcome.CommentId.Should().Be(999000);
        outcome.Url.Should().Be("https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/124442#999000");
    }
}

public class UpdateTests
{
    [Fact]
    public async Task ReplacesTheCommentTheIdNames()
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, 1, "124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>corrected</p>", "27054693", dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Updated);
        outcome.CommentId.Should().Be(27054693);
        outcome.Version.Should().Be(2);
        az.PatchCalls.Should().ContainSingle();
        az.PostCalls.Should().BeEmpty("an update must never add a second comment");
    }

    [Fact]
    public async Task RoutesTheUpdateThroughTheCommentId()
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, 1, "124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: false);

        az.PatchCalls.Should().ContainSingle().Subject.Should().Contain("commentId=27054693");
    }

    [Fact]
    public async Task RefusesACommentThatCannotBeRead()
    {
        var az = FakeAz.WithBug("124442");
        az.FailCommentReadFor.Add("27054693");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Contain("comment 27054693 could not be read");
        outcome.Message.Should().Contain("TF401232");
        outcome.Message.Should().NotContain("second line");
        az.WriteCalls.Should().BeEmpty("nothing may be written when the target comment cannot be confirmed");
    }

    [Fact]
    public async Task RefusesACommentBelongingToAnotherWorkItem()
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, 1, "999999");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Contain("belongs to work item 999999, not 124442");
        az.WriteCalls.Should().BeEmpty("a copied comment id must not rewrite another item's history");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task FailsWhenTheVersionDidNotMoveOn(int landedVersion)
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, 1, "124442");
        az.ForceLandedVersion = landedVersion;
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Contain("the replacement did not land");
    }

    [Theory]
    [InlineData(3, 4)]
    [InlineData(7, 8)]
    public async Task AcceptsAnyVersionHigherThanTheOneItReplaced(int before, int after)
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, before, "124442");
        az.ForceLandedVersion = after;
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Updated);
        outcome.Version.Should().Be(after);
    }
}

public class DryRunTests
{
    [Fact]
    public async Task DryRunCreateWritesNothing()
    {
        var az = FakeAz.WithBug("124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: true);

        outcome.Kind.Should().Be(OutcomeKind.WouldCreate);
        az.WriteCalls.Should().BeEmpty();
        az.Bodies.Should().BeEmpty();
    }

    [Fact]
    public async Task DryRunUpdateStillChecksTheCommentButWritesNothing()
    {
        var az = FakeAz.WithBug("124442");
        az.Comments["27054693"] = (27054693, 4, "124442");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", "27054693", dryRun: true);

        outcome.Kind.Should().Be(OutcomeKind.WouldUpdate);
        outcome.CommentId.Should().Be(27054693);
        outcome.Version.Should().Be(4);
        az.CommentReadCalls.Should().ContainSingle("a dry run should still prove the comment is replaceable");
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task DryRunOnAMissingWorkItemFailsWithoutWriting()
    {
        var az = new FakeAz();
        az.FailShowFor.Add("999999");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("999999", "<p>x</p>", null, dryRun: true);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        az.WriteCalls.Should().BeEmpty();
    }
}

public class FailureTests
{
    [Fact]
    public async Task ReportsOnlyTheFirstLineWhenTheWorkItemCannotBeRead()
    {
        var az = new FakeAz();
        az.FailShowFor.Add("999999");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("999999", "<p>x</p>", null, dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Be("TF401232: Work item does not exist");
        az.WriteCalls.Should().BeEmpty("a comment must never be posted to an item we could not read");
    }

    [Fact]
    public async Task FailsWhenTheWorkItemResponseIsUnreadable()
    {
        var az = new FakeAz();
        az.Items["124442"] = ("", "");
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Contain("could not read the work item type");
        az.WriteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportsTheFirstLineWhenTheWriteItselfFails()
    {
        var az = FakeAz.WithBug("124442");
        az.FailWrite = true;
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Be("TF401232: something went wrong");
    }

    [Theory]
    [InlineData("""{"count":0}""")]
    [InlineData("""{"id":0}""")]
    [InlineData("not json at all")]
    [InlineData("")]
    public async Task FailsWhenTheWriteResponseCarriesNoComment(string response)
    {
        var az = FakeAz.WithBug("124442");
        az.WriteResponseOverride = response;
        var plugin = new UpsertWorkItemCommentPlugin(az);

        var outcome = await plugin.ApplyAsync("124442", "<p>x</p>", null, dryRun: false);

        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Message.Should().Contain("cannot be confirmed");
    }
}

public class RenderTests
{
    [Fact]
    public void RendersACreate() =>
        UpsertWorkItemCommentPlugin.Render(new CommentOutcome("124442", OutcomeKind.Created, 27054693, "Bug", "a title", 1))
            .Should().Be("AB#124442 | Bug | comment 27054693 added | a title");

    [Fact]
    public void RendersAnUpdateWithTheVersionItLandedAt() =>
        UpsertWorkItemCommentPlugin.Render(new CommentOutcome("124442", OutcomeKind.Updated, 27054693, "Bug", "a title", 2))
            .Should().Be("AB#124442 | Bug | comment 27054693 replaced, now version 2 | a title");

    [Fact]
    public void ADryRunDoesNotPretendSomethingHappened() =>
        UpsertWorkItemCommentPlugin.Render(new CommentOutcome("124442", OutcomeKind.WouldCreate, 0, "Bug", "a title"))
            .Should().Be("AB#124442 | Bug | would add a comment | a title");

    [Fact]
    public void ADryRunUpdateNamesTheCommentItWouldReplace() =>
        UpsertWorkItemCommentPlugin.Render(new CommentOutcome("124442", OutcomeKind.WouldUpdate, 27054693, "Bug", "a title", 4))
            .Should().Be("AB#124442 | Bug | would replace comment 27054693 | a title");

    [Fact]
    public void FailedLeadsWithFail() =>
        UpsertWorkItemCommentPlugin.Render(new CommentOutcome("124442", OutcomeKind.Failed, Message: "nope"))
            .Should().Be("FAIL AB#124442: nope");

    [Theory]
    [InlineData("124442", 27054693L, "https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/124442#27054693")]
    [InlineData("1", 2L, "https://dev.azure.com/storefeeder/StoreFeeder%20Classic/_workitems/edit/1#2")]
    public void BuildsAnAnchoredWorkItemUrl(string workItemId, long commentId, string expected) =>
        UpsertWorkItemCommentPlugin.UrlFor(workItemId, commentId).Should().Be(expected);

    [Fact]
    public void CarriesNoEmDash() =>
        new UpsertWorkItemCommentPlugin().HelpText.Should().NotContain("—");
}

internal static class Fixtures
{
    public static string WorkItem(string type, string title) => $$"""
        {
          "id": 124442,
          "fields": {
            "System.WorkItemType": "{{type}}",
            "System.Title": "{{title}}"
          }
        }
        """;

    public static string Comment(long id, int version, string workItemId) => $$"""
        {
          "id": {{id}},
          "version": {{version}},
          "workItemId": {{(workItemId.Length == 0 ? "0" : workItemId)}},
          "format": "html",
          "text": "<p>whatever</p>"
        }
        """;
}
