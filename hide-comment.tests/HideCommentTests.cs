using FluentAssertions;
using Gavin.Plugins.HideComment;
using Xunit;

namespace HideComment.Tests;

public sealed class HideCommentTests
{
    private const string PullUrl = "https://github.com/StoreFeeder/sfclassic-service/pull/1501";
    private const string MyReviewUrl = PullUrl + "#pullrequestreview-111";
    private const string TheirReviewUrl = PullUrl + "#pullrequestreview-222";
    private const string MyInlineUrl = PullUrl + "#discussion_r333";
    private const string MyHiddenUrl = PullUrl + "#issuecomment-444";

    private static string InventoryJson(bool morePages = false) => """
        {"data":{"viewer":{"login":"gavinBurton"},"repository":{"pullRequest":{
          "comments":{"pageInfo":{"hasNextPage":@MORE@},"nodes":[
            {"id":"IC_hidden","url":"@HIDDEN@","isMinimized":true,"createdAt":"2026-01-01T00:00:00Z","bodyText":"old","author":{"login":"gavinBurton"}}]},
          "reviews":{"pageInfo":{"hasNextPage":false},"nodes":[
            {"id":"PRR_mine","url":"@MINE@","isMinimized":false,"createdAt":"2026-03-01T00:00:00Z","bodyText":"Verdict: changes\nrequested","author":{"login":"gavinBurton"}},
            {"id":"PRR_old","url":"@OLD@","isMinimized":false,"createdAt":"2026-02-01T00:00:00Z","bodyText":"older","author":{"login":"gavinBurton"}},
            {"id":"PRR_theirs","url":"@THEIRS@","isMinimized":false,"createdAt":"2026-01-01T00:00:00Z","bodyText":"hi","author":{"login":"someoneElse"}},
            {"id":"PRR_ghost","url":"@PULL@#pullrequestreview-555","isMinimized":false,"createdAt":"2026-01-01T00:00:00Z","bodyText":"x","author":null}]},
          "reviewThreads":{"pageInfo":{"hasNextPage":false},"nodes":[
            {"comments":{"pageInfo":{"hasNextPage":false},"nodes":[
              {"id":"PRRC_mine","url":"@INLINE@","isMinimized":false,"createdAt":"2026-01-01T00:00:00Z","bodyText":"nit","author":{"login":"GavinBurton"}}]}}]}
        }}}}
        """
        .Replace("@MORE@", morePages ? "true" : "false")
        .Replace("@HIDDEN@", MyHiddenUrl)
        .Replace("@MINE@", MyReviewUrl)
        .Replace("@OLD@", PullUrl + "#pullrequestreview-100")
        .Replace("@THEIRS@", TheirReviewUrl)
        .Replace("@PULL@", PullUrl)
        .Replace("@INLINE@", MyInlineUrl);

    private static string ChangedJson(bool minimized, bool unhide) => (unhide
            ? """{"data":{"unminimizeComment":{"unminimizedComment":{"isMinimized":@STATE@}}}}"""
            : """{"data":{"minimizeComment":{"minimizedComment":{"isMinimized":@STATE@}}}}""")
        .Replace("@STATE@", minimized ? "true" : "false");

    private sealed class FakeGh : IGitHubRunner
    {
        private readonly Queue<GhResult> _answers;

        public FakeGh(params GhResult[] answers) => _answers = new Queue<GhResult>(answers);

        public List<string> Requests { get; } = [];

        public int MutationCount => Requests.Count(request => request.Contains("minimizeComment") || request.Contains("unminimizeComment"));

        public Task<GhResult> GraphQlAsync(string requestJson)
        {
            Requests.Add(requestJson);
            return Task.FromResult(_answers.Dequeue());
        }
    }

    private static GhResult Ok(string json) => new(0, json, "");

    private static async Task<int> RunAsync(FakeGh gh, params string[] args) =>
        await new HideCommentPlugin(gh).RunAsync(args);

    [Fact]
    public async Task HidesOneOwnReviewAsOutdatedAndConfirmsFromTheResponse()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(true, false)));

        var exit = await RunAsync(gh, $"url={MyReviewUrl}");

        exit.Should().Be(0);
        gh.MutationCount.Should().Be(1);
        gh.Requests[1].Should().Contain("PRR_mine").And.Contain("OUTDATED");
    }

    [Fact]
    public async Task RefusesSomeoneElsesItemWithoutWriting()
    {
        var gh = new FakeGh(Ok(InventoryJson()));

        var exit = await RunAsync(gh, $"url={TheirReviewUrl}");

        exit.Should().Be(1);
        gh.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task AllMineHidesEveryVisibleOwnItemAndSkipsOthersAndAlreadyHidden()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(true, false)), Ok(ChangedJson(true, false)), Ok(ChangedJson(true, false)));

        var exit = await RunAsync(gh, $"url={PullUrl}", "--all-mine");

        exit.Should().Be(0);
        gh.MutationCount.Should().Be(3);
        gh.Requests.Skip(1).Should().Contain(request => request.Contains("PRR_mine"));
        gh.Requests.Skip(1).Should().Contain(request => request.Contains("PRRC_mine"));
        gh.Requests.Should().NotContain(request => request.Contains("PRR_theirs") && request.Contains("minimizeComment"));
        gh.Requests.Should().NotContain(request => request.Contains("IC_hidden") && request.Contains("minimizeComment"));
    }

    [Fact]
    public async Task ReviewsOnlyKeepLatestHidesOnlyTheOlderReview()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(true, false)));

        var exit = await RunAsync(gh, $"url={PullUrl}", "--all-mine", "--reviews-only", "--keep-latest");

        exit.Should().Be(0);
        gh.MutationCount.Should().Be(1);
        gh.Requests[1].Should().Contain("PRR_old");
    }

    [Fact]
    public async Task SeveralUrlsAreSweptAndAFailureOnOneDoesNotStopTheRest()
    {
        var gh = new FakeGh(
            new GhResult(1, "", "boom"),
            Ok(InventoryJson()),
            Ok(ChangedJson(true, false)));

        var exit = await RunAsync(gh, $"url={PullUrl}", $"url={PullUrl.Replace("1501", "1502")}", "--all-mine", "--reviews-only", "--keep-latest");

        exit.Should().Be(1);
        gh.MutationCount.Should().Be(1);
    }

    [Theory]
    [InlineData("--reviews-only")]
    [InlineData("--keep-latest")]
    public async Task NarrowingFlagsWithoutAllMineAreRefusedBeforeAnyCall(string flag)
    {
        var gh = new FakeGh();

        var exit = await RunAsync(gh, $"url={MyReviewUrl}", flag);

        exit.Should().Be(1);
        gh.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DryRunReadsButNeverWrites()
    {
        var gh = new FakeGh(Ok(InventoryJson()));

        var exit = await RunAsync(gh, $"url={PullUrl}", "--all-mine", "--dry-run");

        exit.Should().Be(0);
        gh.Requests.Should().HaveCount(1);
        gh.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task ABarePullRequestUrlWithoutAllMineIsRefusedBeforeAnyCall()
    {
        var gh = new FakeGh();

        var exit = await RunAsync(gh, $"url={PullUrl}");

        exit.Should().Be(1);
        gh.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AnItemUrlWithAllMineIsContradictoryAndRefusedBeforeAnyCall()
    {
        var gh = new FakeGh();

        var exit = await RunAsync(gh, $"url={MyReviewUrl}", "--all-mine");

        exit.Should().Be(1);
        gh.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--reason=nonsense")]
    [InlineData("--bogus")]
    public async Task BadArgumentsAreRefusedBeforeAnyCall(string badArgument)
    {
        var gh = new FakeGh();

        var exit = await RunAsync(gh, $"url={MyReviewUrl}", badArgument);

        exit.Should().Be(1);
        gh.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ReasonIsAcceptedInAnyCasingAndHyphenForm()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(true, false)));

        var exit = await RunAsync(gh, $"url={MyReviewUrl}", "--reason=off-topic");

        exit.Should().Be(0);
        gh.Requests[1].Should().Contain("OFF_TOPIC");
    }

    [Fact]
    public async Task AnItemAlreadyHiddenIsANoOpWithNoWrite()
    {
        var gh = new FakeGh(Ok(InventoryJson()));

        var exit = await RunAsync(gh, $"url={MyHiddenUrl}");

        exit.Should().Be(0);
        gh.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task UnhideShowsAHiddenItemWithTheUnminimizeMutation()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(false, true)));

        var exit = await RunAsync(gh, $"url={MyHiddenUrl}", "--unhide");

        exit.Should().Be(0);
        gh.Requests[1].Should().Contain("unminimizeComment").And.Contain("IC_hidden");
    }

    [Fact]
    public async Task ASuccessfulCallThatLeavesTheItemVisibleFails()
    {
        var gh = new FakeGh(Ok(InventoryJson()), Ok(ChangedJson(false, false)));

        var exit = await RunAsync(gh, $"url={MyReviewUrl}");

        exit.Should().Be(1);
    }

    [Fact]
    public async Task AGraphQlErrorFails()
    {
        var gh = new FakeGh(Ok(InventoryJson()), new GhResult(1, """{"errors":[{"message":"Resource not accessible"}]}""", ""));

        var exit = await RunAsync(gh, $"url={MyReviewUrl}");

        exit.Should().Be(1);
    }

    [Fact]
    public async Task ATooLargePullRequestIsRefusedWholeWithNoWrite()
    {
        var gh = new FakeGh(Ok(InventoryJson(morePages: true)));

        var exit = await RunAsync(gh, $"url={PullUrl}", "--all-mine");

        exit.Should().Be(1);
        gh.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task AnUnknownItemUrlIsRefusedWithNoWrite()
    {
        var gh = new FakeGh(Ok(InventoryJson()));

        var exit = await RunAsync(gh, $"url={PullUrl}#pullrequestreview-999");

        exit.Should().Be(1);
        gh.MutationCount.Should().Be(0);
    }

    [Theory]
    [InlineData("https://api.github.com/repos/o/r/pulls/1")]
    [InlineData("https://github.com/o/r/issues/1")]
    [InlineData("https://example.com/o/r/pull/1")]
    [InlineData("https://github.com/o/r/pull/abc")]
    public void UrlsThatAreNotPullRequestsAreRejected(string url)
    {
        PullRequestTargetParser.Parse(url).IsRecognised.Should().BeFalse();
    }

    [Fact]
    public void TheFragmentIsKeptAsTheItemName()
    {
        var parse = PullRequestTargetParser.Parse(MyInlineUrl);

        parse.Target!.Fragment.Should().Be("#discussion_r333");
        parse.Target.NamesOneItem.Should().BeTrue();
    }

    [Fact]
    public void ADeletedAuthorIsParsedAsNoOneAndNeverMatchesTheViewer()
    {
        var inventory = CommentInventoryParser.Parse(InventoryJson()).Inventory!;

        inventory.Comments.Single(comment => comment.NodeId == "PRR_ghost").IsWrittenBy("gavinBurton").Should().BeFalse();
    }
}
