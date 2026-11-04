using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.UpsertPullRequest.Tests;

public sealed class FakeGitHub : IGitHubRunner
{
    private GhResult _lastView = new(1, "", "");

    public List<string[]> Calls { get; } = [];

    public Queue<GhResult> ViewResults { get; } = new();

    public int WriteExitCode { get; set; }

    public string CreateStdout { get; set; } = "https://github.com/StoreFeeder/sfclassic/pull/42";

    public IReadOnlyList<string[]> Writes =>
        Calls.Where(c => !IsView(c)).ToList();

    public Task<GhResult> RunAsync(IReadOnlyList<string> args)
    {
        var call = args.ToArray();
        Calls.Add(call);

        if (IsView(call))
        {
            if (ViewResults.Count > 0)
                _lastView = ViewResults.Dequeue();
            return Task.FromResult(_lastView);
        }

        if (call.Length >= 2 && call[0] == "pr" && call[1] == "create")
            return Task.FromResult(new GhResult(WriteExitCode, CreateStdout, ""));

        return Task.FromResult(new GhResult(WriteExitCode, "", ""));
    }

    private static bool IsView(string[] call) =>
        call.Length >= 2 && call[0] == "pr" && call[1] == "view";
}

public sealed class TempFiles : IDisposable
{
    private readonly List<string> _paths = [];

    public string Write(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gavin-test-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, content);
        _paths.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var p in _paths)
        {
            try
            {
                File.Delete(p);
            }
            catch (IOException)
            {
            }
        }
    }
}

public class DraftArgumentTests
{
    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData(" true ")]
    public void TrueAsksForDraft(string value)
    {
        var parsed = DraftArgument.Parse(value);

        parsed.IsUnderstood.Should().BeTrue();
        parsed.AsksForAChange.Should().BeTrue();
        parsed.AsksForDraft.Should().BeTrue();
    }

    [Theory]
    [InlineData("false")]
    [InlineData("False")]
    public void FalseAsksForReady(string value)
    {
        var parsed = DraftArgument.Parse(value);

        parsed.IsUnderstood.Should().BeTrue();
        parsed.AsksForAChange.Should().BeTrue();
        parsed.AsksForDraft.Should().BeFalse();
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public void AnythingElseIsNotUnderstoodAndNamesWhatItGot(string value)
    {
        var parsed = DraftArgument.Parse(value);

        parsed.IsUnderstood.Should().BeFalse();
        parsed.Rejection.Should().Contain("true or false");
    }

    [Fact]
    public void AbsentAsksForNoChange()
    {
        DraftArgument.Absent.IsUnderstood.Should().BeTrue();
        DraftArgument.Absent.AsksForAChange.Should().BeFalse();
    }
}

public class PullRequestStateTests
{
    [Fact]
    public void NoneDoesNotExist() => PullRequestState.None.Exists.Should().BeFalse();

    [Theory]
    [InlineData("OPEN", true)]
    [InlineData("open", true)]
    [InlineData("MERGED", false)]
    [InlineData("CLOSED", false)]
    public void IsOpenReadsTheState(string state, bool expected) =>
        new PullRequestState(true, 1, state, false, "").IsOpen.Should().Be(expected);

    [Theory]
    [InlineData(true, "draft")]
    [InlineData(false, "ready for review")]
    public void ReviewReadinessNamesTheState(bool isDraft, string expected) =>
        new PullRequestState(true, 1, "OPEN", isDraft, "").ReviewReadiness.Should().Be(expected);
}

public class UpsertPullRequestPluginTests
{
    private const string Repo = "StoreFeeder/sfclassic";

    private static GhResult View(int number, string state, bool isDraft) =>
        new(0, $$"""
            {"number":{{number}},"state":"{{state}}","isDraft":{{(isDraft ? "true" : "false")}},"url":"https://github.com/StoreFeeder/sfclassic/pull/{{number}}"}
            """, "");

    private static readonly GhResult NoPullRequest = new(1, "", "");

    private static string[] Args(string body, string? draft = null)
    {
        var args = new List<string>
        {
            "title=Add the preview",
            $"body={body}",
            $"repo={Repo}",
            "base=main",
            "head=wip/preview",
        };

        if (draft is not null)
            args.Add($"draft={draft}");

        return args.ToArray();
    }

    private static string[]? FindCall(FakeGitHub gh, string subcommand) =>
        gh.Calls.FirstOrDefault(c => c.Length >= 2 && c[0] == "pr" && c[1] == subcommand);

    [Fact]
    public async Task DraftOnAMergedPullRequestIsRefusedAndWritesNothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "MERGED", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        exit.Should().Be(1);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task DraftOnAClosedPullRequestIsRefusedAndWritesNothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "CLOSED", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "false"));

        exit.Should().Be(1);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AMergedPullRequestStillTakesATitleAndBodyUpdateWhenDraftIsOmitted()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "MERGED", false));
        gh.ViewResults.Enqueue(View(42, "MERGED", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body")));

        exit.Should().Be(0);
        FindCall(gh, "edit").Should().NotBeNull();
        FindCall(gh, "ready").Should().BeNull();
    }

    [Fact]
    public async Task ADraftValueThatIsNotTrueOrFalseNeverReachesGitHub()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "maybe"));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatingWithDraftTrueAddsTheDraftFlag()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(NoPullRequest);
        gh.ViewResults.Enqueue(View(42, "OPEN", true));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        exit.Should().Be(0);
        FindCall(gh, "create").Should().Contain("--draft");
    }

    [Fact]
    public async Task CreatingWithDraftFalseDoesNotAddTheDraftFlag()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(NoPullRequest);
        gh.ViewResults.Enqueue(View(42, "OPEN", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "false"));

        exit.Should().Be(0);
        FindCall(gh, "create").Should().NotContain("--draft");
    }

    [Fact]
    public async Task CreatingWithoutDraftDoesNotAddTheDraftFlag()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(NoPullRequest);
        gh.ViewResults.Enqueue(View(42, "OPEN", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body")));

        exit.Should().Be(0);
        FindCall(gh, "create").Should().NotContain("--draft");
    }

    [Fact]
    public async Task ConvertingAReadyPullRequestBackToDraftUndoesReady()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "OPEN", false));
        gh.ViewResults.Enqueue(View(42, "OPEN", true));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        exit.Should().Be(0);
        FindCall(gh, "ready").Should().Equal("pr", "ready", "42", "--repo", Repo, "--undo");
    }

    [Fact]
    public async Task MarkingADraftPullRequestReadySendsReadyWithoutUndo()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "OPEN", true));
        gh.ViewResults.Enqueue(View(42, "OPEN", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "false"));

        exit.Should().Be(0);
        FindCall(gh, "ready").Should().Equal("pr", "ready", "42", "--repo", Repo);
    }

    [Fact]
    public async Task APullRequestAlreadyInTheRequestedStateIsNotReSent()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "OPEN", true));
        gh.ViewResults.Enqueue(View(42, "OPEN", true));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        exit.Should().Be(0);
        FindCall(gh, "ready").Should().BeNull();
    }

    [Fact]
    public async Task OmittingDraftLeavesAnOpenPullRequestsStateAlone()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "OPEN", true));
        gh.ViewResults.Enqueue(View(42, "OPEN", true));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body")));

        exit.Should().Be(0);
        FindCall(gh, "ready").Should().BeNull();
    }

    [Fact]
    public async Task TheDraftStateIsReadBackAfterTheChangeRatherThanAssumed()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        gh.ViewResults.Enqueue(View(42, "OPEN", false));
        gh.ViewResults.Enqueue(View(42, "OPEN", true));

        await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        var readyIndex = gh.Calls.FindIndex(c => c.Length >= 2 && c[1] == "ready");
        var lastViewIndex = gh.Calls.FindLastIndex(c => c.Length >= 2 && c[1] == "view");

        readyIndex.Should().BeGreaterThan(-1);
        lastViewIndex.Should().BeGreaterThan(readyIndex);
    }

    [Fact]
    public async Task AFailedDraftChangeIsReportedAsAFailure()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub { WriteExitCode = 1 };
        gh.ViewResults.Enqueue(View(42, "OPEN", false));

        var exit = await new UpsertPullRequestPlugin(gh).RunAsync(Args(files.Write("body"), "true"));

        exit.Should().Be(1);
    }
}
