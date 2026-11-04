using FluentAssertions;
using Gavin.Plugins.RequestReview;
using Xunit;

namespace Gavin.Plugins.RequestReview.Tests;

public static class Fixtures
{
    public const string PullWithFivePendingHumans = """
        {
          "number": 9197,
          "head": { "sha": "6f1c2d9ab4e7f0c3d8a5b2e1f4c7a0d3b6e9f2c5" },
          "requested_reviewers": [
            { "login": "stephenclarkstorefeeder", "type": "User" },
            { "login": "JoeNoble92", "type": "User" },
            { "login": "NeilRobinsonSF", "type": "User" },
            { "login": "shaun-storefeeder", "type": "User" },
            { "login": "sfJamesMoran", "type": "User" }
          ],
          "requested_teams": [
            { "name": "StoreFeeder Classic Dev Team", "slug": "storefeeder-classic-dev-team" }
          ]
        }
        """;

    public const string PullWithNobodyPending = """
        {
          "number": 9197,
          "head": { "sha": "6f1c2d9ab4e7f0c3d8a5b2e1f4c7a0d3b6e9f2c5" },
          "requested_reviewers": [],
          "requested_teams": []
        }
        """;

    public const string ReviewsWithCopilotOnly = """
        [
          {
            "id": 3450011922,
            "user": { "login": "copilot-pull-request-reviewer", "type": "Bot" },
            "state": "COMMENTED",
            "commit_id": "0a1b2c3d4e5f60718293a4b5c6d7e8f901234567",
            "submitted_at": "2026-09-08T09:44:02Z"
          }
        ]
        """;

    public const string ReviewsWithHumanVerdict = """
        [
          {
            "id": 3450011923,
            "user": { "login": "NeilRobinsonSF", "type": "User" },
            "state": "CHANGES_REQUESTED",
            "commit_id": "0a1b2c3d4e5f60718293a4b5c6d7e8f901234567",
            "submitted_at": "2026-09-11T10:50:00Z"
          }
        ]
        """;

    public const string ReviewsEmpty = "[]";

    public const string TimelineWithOneCopilotRequest = """
        [
          [
            {
              "event": "review_requested",
              "created_at": "2026-09-08T09:41:27Z",
              "review_requester": { "login": "gavinBurtonStoreFeeder" },
              "requested_reviewer": { "login": "Copilot", "type": "Bot" }
            },
            {
              "event": "review_requested",
              "created_at": "2026-09-08T09:41:28Z",
              "review_requester": { "login": "gavinBurtonStoreFeeder" },
              "requested_reviewer": { "login": "NeilRobinsonSF", "type": "User" }
            },
            {
              "event": "commented",
              "created_at": "2026-09-09T11:00:00Z"
            }
          ]
        ]
        """;

    public const string TimelineWithTwoCopilotRequests = """
        [
          [
            {
              "event": "review_requested",
              "created_at": "2026-09-08T09:41:27Z",
              "review_requester": { "login": "gavinBurtonStoreFeeder" },
              "requested_reviewer": { "login": "Copilot", "type": "Bot" }
            },
            {
              "event": "review_requested",
              "created_at": "2026-09-08T09:41:28Z",
              "review_requester": { "login": "gavinBurtonStoreFeeder" },
              "requested_reviewer": { "login": "NeilRobinsonSF", "type": "User" }
            }
          ],
          [
            {
              "event": "review_requested",
              "created_at": "2026-10-13T14:01:23Z",
              "review_requester": { "login": "gavinBurtonStoreFeeder" },
              "requested_reviewer": { "login": "Copilot", "type": "Bot" }
            }
          ]
        ]
        """;

    public const string TimelineSinglePageNotSlurped = """
        [
          {
            "event": "review_requested",
            "created_at": "2026-10-13T14:01:23Z",
            "review_requester": { "login": "gavinBurtonStoreFeeder" },
            "requested_reviewer": { "login": "Copilot", "type": "Bot" }
          }
        ]
        """;

    public const string CollaboratorRefusal =
        "gh: Reviews may only be requested from collaborators. One or more of the users or teams you specified is not a collaborator of the StoreFeeder/sfclassic repository. (HTTP 422)";

    public const string PullUrl = "https://github.com/StoreFeeder/sfclassic/pull/9197";
}

public sealed class FakeGitHub : IGitHubRunner
{
    private int _pullCalls;
    private int _timelineCalls;

    public List<string> Gets { get; } = [];
    public List<(string Path, string Method, string Json)> Writes { get; } = [];

    public List<string> PullResponses { get; set; } = [Fixtures.PullWithNobodyPending];
    public List<string> ReviewsResponses { get; set; } = [Fixtures.ReviewsEmpty];
    public List<string> TimelineResponses { get; set; } = [Fixtures.TimelineWithOneCopilotRequest];
    public GhResult WriteResult { get; set; } = new(0, "{}", string.Empty);

    public Task<GhResult> GetAsync(string apiPath)
    {
        Gets.Add(apiPath);

        if (apiPath.Contains("/reviews", StringComparison.Ordinal))
        {
            return Task.FromResult(new GhResult(0, Pick(ReviewsResponses, _pullCalls), string.Empty));
        }

        var body = Pick(PullResponses, _pullCalls);
        _pullCalls++;
        return Task.FromResult(new GhResult(0, body, string.Empty));
    }

    public Task<GhResult> GetAllPagesAsync(string apiPath)
    {
        Gets.Add(apiPath);
        var body = Pick(TimelineResponses, _timelineCalls);
        _timelineCalls++;
        return Task.FromResult(new GhResult(0, body, string.Empty));
    }

    public Task<GhResult> SendJsonAsync(string apiPath, string method, string json)
    {
        Writes.Add((apiPath, method, json));
        return Task.FromResult(WriteResult);
    }

    private static string Pick(List<string> responses, int index) =>
        responses[Math.Min(index, responses.Count - 1)];
}

public sealed class ReviewerIdentityTests
{
    [Theory]
    [InlineData("copilot-pull-request-reviewer")]
    [InlineData("copilot-pull-request-reviewer[bot]")]
    [InlineData("Copilot")]
    [InlineData("COPILOT")]
    public void EveryCopilotSpellingResolvesToTheBotIdentity(string login)
    {
        var reviewer = ReviewerIdentity.For(login);

        reviewer.IsBot.Should().BeTrue();
        reviewer.RequestLogin.Should().Be("copilot-pull-request-reviewer[bot]");
        reviewer.TimelineLogin.Should().Be("Copilot");
        reviewer.ReviewLogin.Should().Be("copilot-pull-request-reviewer");
    }

    [Fact]
    public void AHumanLoginIsTheSameInAllThreePlaces()
    {
        var reviewer = ReviewerIdentity.For("NeilRobinsonSF");

        reviewer.IsBot.Should().BeFalse();
        reviewer.RequestLogin.Should().Be("NeilRobinsonSF");
        reviewer.TimelineLogin.Should().Be("NeilRobinsonSF");
        reviewer.ReviewLogin.Should().Be("NeilRobinsonSF");
    }

    [Fact]
    public void TheBotMatchesTimelineEventsUnderItsThirdSpelling()
    {
        ReviewerIdentity.Copilot.MatchesTimelineLogin("Copilot").Should().BeTrue();
    }

    [Fact]
    public void AHumanDoesNotMatchAnUnrelatedLogin()
    {
        ReviewerIdentity.For("NeilRobinsonSF").MatchesTimelineLogin("JoeNoble92").Should().BeFalse();
    }
}

public sealed class UrlParsingTests
{
    [Fact]
    public void APullRequestUrlGivesOwnerRepoAndNumber()
    {
        var parse = PullRequestUrlParser.Parse(Fixtures.PullUrl);

        parse.IsRecognised.Should().BeTrue();
        parse.PullRequest!.Owner.Should().Be("StoreFeeder");
        parse.PullRequest.Repo.Should().Be("sfclassic");
        parse.PullRequest.Number.Should().Be(9197);
    }

    [Fact]
    public void AFragmentOnTheUrlIsIgnored()
    {
        var parse = PullRequestUrlParser.Parse(Fixtures.PullUrl + "#pullrequestreview-123");

        parse.IsRecognised.Should().BeTrue();
        parse.PullRequest!.Number.Should().Be(9197);
    }

    [Fact]
    public void AnIssueUrlIsRefusedBecauseReviewsLiveOnPullRequests()
    {
        var parse = PullRequestUrlParser.Parse("https://github.com/StoreFeeder/sfclassic/issues/9197");

        parse.IsRecognised.Should().BeFalse();
        parse.Message.Should().Contain("issue url");
    }

    [Fact]
    public void AnApiUrlIsRefused()
    {
        var parse = PullRequestUrlParser.Parse("https://api.github.com/repos/StoreFeeder/sfclassic/pulls/9197");

        parse.IsRecognised.Should().BeFalse();
        parse.Message.Should().Contain("api.github.com");
    }

    [Fact]
    public void TheRequestedReviewersPathIsTheEndpointTheRequestGoesTo()
    {
        var parse = PullRequestUrlParser.Parse(Fixtures.PullUrl);

        parse.PullRequest!.RequestedReviewersPath
            .Should().Be("repos/StoreFeeder/sfclassic/pulls/9197/requested_reviewers");
    }

    [Fact]
    public void TheTimelinePathUsesTheIssuesRouteRatherThanThePullsOne()
    {
        var parse = PullRequestUrlParser.Parse(Fixtures.PullUrl);

        parse.PullRequest!.TimelinePath.Should().StartWith("repos/StoreFeeder/sfclassic/issues/9197/timeline");
    }
}

public sealed class TimelineParsingTests
{
    [Fact]
    public async Task ASlurpedMultiPageTimelineIsFlattened()
    {
        var gh = new FakeGitHub { TimelineResponses = [Fixtures.TimelineWithTwoCopilotRequests] };
        var pullRequest = PullRequestUrlParser.Parse(Fixtures.PullUrl).PullRequest!;

        var read = await ReviewStateReader.ReadRequestEventsAsync(gh, pullRequest);

        read.IsSuccess.Should().BeTrue();
        read.Events!.Count(evt => evt.ReviewerLogin == "Copilot").Should().Be(2);
    }

    [Fact]
    public async Task ASinglePageTimelineThatWasNotSlurpedStillParses()
    {
        var gh = new FakeGitHub { TimelineResponses = [Fixtures.TimelineSinglePageNotSlurped] };
        var pullRequest = PullRequestUrlParser.Parse(Fixtures.PullUrl).PullRequest!;

        var read = await ReviewStateReader.ReadRequestEventsAsync(gh, pullRequest);

        read.IsSuccess.Should().BeTrue();
        read.Events!.Should().ContainSingle();
    }

    [Fact]
    public async Task EventsThatAreNotReviewRequestsAreIgnored()
    {
        var gh = new FakeGitHub { TimelineResponses = [Fixtures.TimelineWithOneCopilotRequest] };
        var pullRequest = PullRequestUrlParser.Parse(Fixtures.PullUrl).PullRequest!;

        var read = await ReviewStateReader.ReadRequestEventsAsync(gh, pullRequest);

        read.Events!.Should().HaveCount(2);
    }
}

public sealed class DecisionTests
{
    [Fact]
    public void APendingReviewerIsANoOp()
    {
        var state = new PullRequestReviewState(["NeilRobinsonSF"], []);

        var decision = ReviewerDecisions.Decide(ReviewerIdentity.For("NeilRobinsonSF"), state);

        decision.ShouldSend.Should().BeFalse();
        decision.Reason.Should().Contain("still pending");
    }

    [Fact]
    public void AReviewerWhoHasAlreadyGivenAVerdictIsSent()
    {
        var state = new PullRequestReviewState([], ["NeilRobinsonSF"]);

        var decision = ReviewerDecisions.Decide(ReviewerIdentity.For("NeilRobinsonSF"), state);

        decision.ShouldSend.Should().BeTrue();
        decision.Reason.Should().Contain("fresh look");
    }

    [Fact]
    public void AReviewerNobodyHasAskedIsSent()
    {
        var state = new PullRequestReviewState([], []);

        ReviewerDecisions.Decide(ReviewerIdentity.For("JoeNoble92"), state).ShouldSend.Should().BeTrue();
    }

    [Fact]
    public void TheBotIsSentEvenThoughItNeverAppearsAsPending()
    {
        var state = new PullRequestReviewState(["NeilRobinsonSF"], []);

        var decision = ReviewerDecisions.Decide(ReviewerIdentity.Copilot, state);

        decision.ShouldSend.Should().BeTrue();
    }

    [Fact]
    public void TheBotIsRecognisedAsHavingReviewedUnderItsReviewSpelling()
    {
        var state = new PullRequestReviewState([], ["copilot-pull-request-reviewer"]);

        ReviewerDecisions.Decide(ReviewerIdentity.Copilot, state).Reason.Should().Contain("fresh look");
    }
}

public sealed class RequestReviewPluginTests
{
    private static RequestReviewPlugin Plugin(FakeGitHub gh) => new(gh);

    [Fact]
    public void TheBodySendsTheBotSuffixedLoginForCopilot()
    {
        RequestReviewPlugin.BuildBody([ReviewerIdentity.Copilot])
            .Should().Be("""{"reviewers":["copilot-pull-request-reviewer[bot]"]}""");
    }

    [Fact]
    public async Task AMissingUrlWritesNothing()
    {
        var gh = new FakeGitHub();

        var exit = await Plugin(gh).RunAsync(["--copilot"]);

        exit.Should().Be(1);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task NoReviewerWritesNothing()
    {
        var gh = new FakeGitHub();

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}"]);

        exit.Should().Be(1);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnrecognisedArgumentWritesNothing()
    {
        var gh = new FakeGitHub();

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--reviewer=JoeNoble92", "--force"]);

        exit.Should().Be(1);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ADryRunWritesNothing()
    {
        var gh = new FakeGitHub();

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--copilot", "--dry-run"]);

        exit.Should().Be(0);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AReviewerWhoIsAlreadyPendingProducesNoWriteAndSucceeds()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithFivePendingHumans],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF"]);

        exit.Should().Be(0);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ACopilotRequestConfirmedByANewTimelineEventSucceeds()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsWithCopilotOnly],
            TimelineResponses = [Fixtures.TimelineWithOneCopilotRequest, Fixtures.TimelineWithTwoCopilotRequests],
        };

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--copilot"]);

        exit.Should().Be(0);
        gh.Writes.Should().ContainSingle();
        gh.Writes[0].Method.Should().Be("POST");
        gh.Writes[0].Json.Should().Contain("copilot-pull-request-reviewer[bot]");
    }

    [Fact]
    public async Task ACopilotRequestThatGainsNoTimelineEventFailsDespiteTheSuccessfulCall()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsWithCopilotOnly],
            TimelineResponses = [Fixtures.TimelineWithOneCopilotRequest, Fixtures.TimelineWithOneCopilotRequest],
        };

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--copilot"]);

        exit.Should().Be(1);
        gh.Writes.Should().ContainSingle();
    }

    [Fact]
    public async Task TheCollaboratorRefusalNamesTheLoginThatWasSent()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending],
            WriteResult = new GhResult(1, string.Empty, Fixtures.CollaboratorRefusal),
        };

        var exit = await Plugin(gh).RunAsync([$"url={Fixtures.PullUrl}", "--reviewer=someoutsider"]);

        exit.Should().Be(1);
        gh.Writes.Should().ContainSingle();
    }

    [Fact]
    public async Task OnlyTheReviewersThatNeedSendingReachTheBody()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithFivePendingHumans],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
            TimelineResponses = [Fixtures.TimelineWithOneCopilotRequest, Fixtures.TimelineWithTwoCopilotRequests],
        };

        var exit = await Plugin(gh).RunAsync(
            [$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF", "--copilot"]);

        exit.Should().Be(0);
        gh.Writes.Should().ContainSingle();
        gh.Writes[0].Json.Should().NotContain("NeilRobinsonSF");
        gh.Writes[0].Json.Should().Contain("copilot-pull-request-reviewer[bot]");
    }

    [Fact]
    public async Task TheSameReviewerGivenTwiceIsSentOnce()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending],
            TimelineResponses = [Fixtures.TimelineWithOneCopilotRequest, Fixtures.TimelineWithTwoCopilotRequests],
        };

        await Plugin(gh).RunAsync(
            [$"url={Fixtures.PullUrl}", "--copilot", "--reviewer=copilot-pull-request-reviewer"]);

        gh.Writes.Should().ContainSingle();
        gh.Writes[0].Json.Should().Be("""{"reviewers":["copilot-pull-request-reviewer[bot]"]}""");
    }
}

public sealed class RemoveTests
{
    [Fact]
    public async Task APendingReviewerIsWithdrawnAndConfirmedGone()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithFivePendingHumans, Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        var exit = await gh.Plugin().RunAsync(
            [$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF", "--remove"]);

        exit.Should().Be(0);
        gh.Writes.Should().ContainSingle();
        gh.Writes[0].Method.Should().Be("DELETE");
    }

    [Fact]
    public async Task AReviewerWhoIsNotPendingHasNothingToWithdraw()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        var exit = await gh.Plugin().RunAsync(
            [$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF", "--remove"]);

        exit.Should().Be(0);
        gh.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AWithdrawalThatLeavesTheReviewerPendingFails()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithFivePendingHumans, Fixtures.PullWithFivePendingHumans],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        var exit = await gh.Plugin().RunAsync(
            [$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF", "--remove"]);

        exit.Should().Be(1);
    }

    [Fact]
    public async Task TheBotsWithdrawalIsReportedAsUnconfirmableRatherThanFailed()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithNobodyPending, Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        var exit = await gh.Plugin().RunAsync([$"url={Fixtures.PullUrl}", "--copilot", "--remove"]);

        exit.Should().Be(0);
        gh.Writes.Should().ContainSingle();
        gh.Writes[0].Method.Should().Be("DELETE");
    }

    [Fact]
    public async Task ARemovalReadsNoTimeline()
    {
        var gh = new FakeGitHub
        {
            PullResponses = [Fixtures.PullWithFivePendingHumans, Fixtures.PullWithNobodyPending],
            ReviewsResponses = [Fixtures.ReviewsEmpty],
        };

        await gh.Plugin().RunAsync([$"url={Fixtures.PullUrl}", "--reviewer=NeilRobinsonSF", "--remove"]);

        gh.Gets.Should().NotContain(path => path.Contains("timeline", StringComparison.Ordinal));
    }
}

public static class FakeGitHubExtensions
{
    public static RequestReviewPlugin Plugin(this FakeGitHub gh) => new(gh);
}
