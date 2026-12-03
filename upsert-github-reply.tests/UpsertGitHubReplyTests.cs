using FluentAssertions;
using Gavin.Plugins.UpsertGitHubReply;
using Xunit;

namespace Gavin.Plugins.UpsertGitHubReply.Tests;

/// Payload shapes captured from real GitHub responses on 2026-08-26, trimmed of repeated url fields
/// but keeping the real nesting and, importantly, the real field order: html_url sits after body, so a
/// parser that happened to depend on position would fail here.
public static class Fixtures
{
    public const string ModelArg = "model=claude-opus-5-5";

    /// POST /repos/{o}/{r}/pulls/{n}/comments/{id}/replies, and GET of a review comment.
    public const string ReviewCommentReply = """
        {
          "url": "https://api.github.com/repos/StoreFeeder/sfclassic-service/pulls/comments/3862433262",
          "pull_request_review_id": 5030033831,
          "id": 3862433262,
          "node_id": "PRRC_kwDOGq0-bc7mOA3u",
          "diff_hunk": "@@ -127,7 +128,7 @@ SELECT TOP 1\n             {LOCAL_CORE_QUERY}\n \n             -- return one single object",
          "path": "src/Domains/SF.Messaging/SF.Messaging.Implementations/Repositories/WebsiteMessagingRepository.cs",
          "commit_id": "064592f42b707579d96cf0a24e6f66e3af58b1d8",
          "original_commit_id": "064592f42b707579d96cf0a24e6f66e3af58b1d8",
          "user": {
            "login": "gavinBurtonStoreFeeder",
            "id": 75983275,
            "node_id": "MDQ6VXNlcjc1OTgzMjc1",
            "type": "User",
            "user_view_type": "public",
            "site_admin": false
          },
          "body": "Done in 0a6ebbe4, using your exact form rather than a bare 0.",
          "created_at": "2026-08-26T11:52:51Z",
          "updated_at": "2026-08-26T11:52:51Z",
          "html_url": "https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3862433262",
          "pull_request_url": "https://api.github.com/repos/StoreFeeder/sfclassic-service/pulls/1501",
          "_links": {
            "self": { "href": "https://api.github.com/repos/StoreFeeder/sfclassic-service/pulls/comments/3862433262" },
            "html": { "href": "https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3862433262" }
          },
          "reactions": { "total_count": 0, "+1": 0, "-1": 0 },
          "start_line": null,
          "line": null,
          "original_line": 131,
          "side": "RIGHT",
          "in_reply_to_id": 3861838428,
          "author_association": "MEMBER",
          "position": 1,
          "subject_type": "line"
        }
        """;

    /// GET /repos/{o}/{r}/issues/comments/{id}, the quote source for a top level comment.
    public const string IssueComment = """
        {
          "url": "https://api.github.com/repos/StoreFeeder/sfclassic/issues/comments/5413098380",
          "html_url": "https://github.com/StoreFeeder/sfclassic/pull/8998#issuecomment-5413098380",
          "issue_url": "https://api.github.com/repos/StoreFeeder/sfclassic/issues/8998",
          "id": 5413098380,
          "node_id": "IC_kwDOBPcNHc8AAAABQqVTjA",
          "user": {
            "login": "NeilRobinsonSF",
            "id": 75983275,
            "type": "User",
            "site_admin": false
          },
          "created_at": "2026-08-25T15:56:26Z",
          "updated_at": "2026-08-25T15:56:26Z",
          "author_association": "MEMBER",
          "body": "original line one\noriginal line two",
          "reactions": { "total_count": 0, "+1": 0, "eyes": 0 },
          "performed_via_github_app": null,
          "minimized": null,
          "pin": null
        }
        """;

    /// GET /repos/{o}/{r}/pulls/{n}/reviews/{id}. A COMMENTED review that carried only inline
    /// comments has an empty body, which is why quoting has to cope with one.
    public const string ReviewWithEmptyBody = """
        {
          "id": 5030033831,
          "node_id": "PRR_kwDOGq0-bc8AAAABK9A5pw",
          "user": { "login": "NeilRobinsonSF", "id": 75983275, "type": "User" },
          "body": "",
          "state": "COMMENTED",
          "html_url": "https://github.com/StoreFeeder/sfclassic-service/pull/1501#pullrequestreview-5030033831",
          "author_association": "MEMBER",
          "submitted_at": "2026-08-26T11:52:51Z",
          "commit_id": "0a6ebbe4fbc512c4ae420f26dbcd42b007cd6868"
        }
        """;

    /// What gh writes to stderr when the api call fails.
    public const string NotFoundStderr =
        "gh: Not Found (HTTP 404)\n{\"message\":\"Not Found\",\"documentation_url\":\"https://docs.github.com/rest\"}";
}

public sealed class FakeGitHub : IGitHubRunner
{
    public List<(string Path, string? Method, string? Json)> Calls { get; } = [];

    public IEnumerable<string> GetPaths => Calls.Where(c => c.Json is null).Select(c => c.Path);
    public IEnumerable<(string Path, string Json)> Posts =>
        Calls.Where(c => c.Json is not null).Select(c => (c.Path, c.Json!));
    public IEnumerable<(string Path, string Method, string Json)> Writes =>
        Calls.Where(c => c.Json is not null).Select(c => (c.Path, c.Method!, c.Json!));

    public GhResult PostResult { get; set; } = new(0, Fixtures.ReviewCommentReply, "");

    public GhResult GetResult { get; set; } = new(0, Fixtures.IssueComment, "");

    public Task<GhResult> GetAsync(string apiPath)
    {
        Calls.Add((apiPath, null, null));
        return Task.FromResult(GetResult);
    }

    public Task<GhResult> SendJsonAsync(string apiPath, string method, string json)
    {
        Calls.Add((apiPath, method, json));
        return Task.FromResult(PostResult);
    }
}

public class FactoryTests
{
    public static TheoryData<string, string, string> RecognisedUrls => new()
    {
        {
            "https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3861838428",
            nameof(ReviewCommentTarget),
            "repos/StoreFeeder/sfclassic-service/pulls/1501/comments/3861838428/replies"
        },
        {
            "https://github.com/StoreFeeder/sfclassic/pull/8998#issuecomment-5413098380",
            nameof(IssueCommentTarget),
            "repos/StoreFeeder/sfclassic/issues/8998/comments"
        },
        {
            "https://github.com/StoreFeeder/sfclassic/pull/8998#pullrequestreview-5020991973",
            nameof(ReviewTarget),
            "repos/StoreFeeder/sfclassic/issues/8998/comments"
        },
        {
            "https://github.com/StoreFeeder/sfclassic-service/pull/1501",
            nameof(ConversationTarget),
            "repos/StoreFeeder/sfclassic-service/issues/1501/comments"
        },
        {
            "https://github.com/StoreFeeder/sfclassic-service/pull/1501/",
            nameof(ConversationTarget),
            "repos/StoreFeeder/sfclassic-service/issues/1501/comments"
        },
        {
            "https://github.com/StoreFeeder/x/issues/12#issuecomment-999",
            nameof(IssueCommentTarget),
            "repos/StoreFeeder/x/issues/12/comments"
        },
        {
            "https://github.com/StoreFeeder/x/issues/12",
            nameof(ConversationTarget),
            "repos/StoreFeeder/x/issues/12/comments"
        },
        {
            "https://github.com/StoreFeeder/x/commit/abc1234def#commitcomment-555",
            nameof(CommitCommentTarget),
            "repos/StoreFeeder/x/commits/abc1234def/comments"
        },
        {
            "https://github.com/StoreFeeder/sfclassic/pull/8998/files#discussion_r42",
            nameof(ReviewCommentTarget),
            "repos/StoreFeeder/sfclassic/pulls/8998/comments/42/replies"
        },
        {
            "https://github.com/StoreFeeder/sfclassic/pull/8998?diff=unified#issuecomment-77",
            nameof(IssueCommentTarget),
            "repos/StoreFeeder/sfclassic/issues/8998/comments"
        },
        {
            "HTTPS://GITHUB.COM/StoreFeeder/sfclassic/pull/8998#issuecomment-77",
            nameof(IssueCommentTarget),
            "repos/StoreFeeder/sfclassic/issues/8998/comments"
        },
        {
            "  https://github.com/StoreFeeder/x/pull/3#discussion_r8  ",
            nameof(ReviewCommentTarget),
            "repos/StoreFeeder/x/pulls/3/comments/8/replies"
        },
    };

    [Theory]
    [MemberData(nameof(RecognisedUrls))]
    public void RecognisedUrlProducesTheRightTargetAndPath(string url, string expectedType, string expectedPath)
    {
        var parse = ReplyTargetFactory.Parse(url);

        parse.IsRecognised.Should().BeTrue($"'{url}' should be understood");
        parse.Target!.GetType().Name.Should().Be(expectedType);
        parse.Target.PostPath.Should().Be(expectedPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url at all")]
    [InlineData("https://gitlab.com/StoreFeeder/x/pull/1")]
    [InlineData("https://github.com/StoreFeeder")]
    [InlineData("https://github.com/StoreFeeder/x/pull")]
    [InlineData("https://github.com/StoreFeeder/x/releases/tag/v1")]
    [InlineData("https://github.com/StoreFeeder/x/pull/notanumber")]
    [InlineData("https://github.com/StoreFeeder/x/pull/0")]
    [InlineData("https://github.com/StoreFeeder/x/pull/-4")]
    [InlineData("https://github.com/StoreFeeder/x/issues/notanumber")]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#somethingelse-9")]
    [InlineData("https://github.com/StoreFeeder/x/issues/1#discussion_r9")]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#discussion_rabc")]
    [InlineData("https://github.com/StoreFeeder/x/commit/abc1234def")]
    [InlineData("https://github.com/StoreFeeder/x/commit/nothex#commitcomment-5")]
    public void UnusableUrlIsRejectedWithAReason(string url)
    {
        var parse = ReplyTargetFactory.Parse(url);

        parse.IsRecognised.Should().BeFalse();
        parse.Target.Should().BeNull();
        parse.Message.Should().NotBeNullOrWhiteSpace("a rejection has to say why");
    }

    [Fact]
    public void AnApiUrlIsRejectedByNameRatherThanMisparsed()
    {
        var parse = ReplyTargetFactory.Parse(
            "https://api.github.com/repos/StoreFeeder/sfclassic-service/pulls/1501/comments/3861838428");

        parse.IsRecognised.Should().BeFalse();
        parse.Message.Should().Contain("api.github.com");
        parse.Message.Should().Contain("browser url");
    }

    [Fact]
    public void ADiscussionSaysWhyItIsNotSupported()
    {
        var parse = ReplyTargetFactory.Parse("https://github.com/StoreFeeder/x/discussions/4#discussioncomment-77");

        parse.IsRecognised.Should().BeFalse();
        parse.Message.Should().Contain("GraphQL");
    }

    [Theory]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#discussion_r9", true)]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#issuecomment-9", false)]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#pullrequestreview-9", false)]
    [InlineData("https://github.com/StoreFeeder/x/pull/1", false)]
    [InlineData("https://github.com/StoreFeeder/x/issues/1", false)]
    [InlineData("https://github.com/StoreFeeder/x/commit/abc1234#commitcomment-9", false)]
    public void ThreadingIsClassifiedByWhatGithubActuallySupports(string url, bool expected)
    {
        ReplyTargetFactory.Parse(url).Target!.IsThreaded.Should().Be(expected);
    }

    [Theory]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#issuecomment-9", "repos/StoreFeeder/x/issues/comments/9")]
    [InlineData("https://github.com/StoreFeeder/x/pull/1#pullrequestreview-9", "repos/StoreFeeder/x/pulls/1/reviews/9")]
    [InlineData("https://github.com/StoreFeeder/x/commit/abc1234#commitcomment-9", "repos/StoreFeeder/x/comments/9")]
    public void AQuotableTargetKnowsWhereItsOriginalLives(string url, string expected)
    {
        ReplyTargetFactory.Parse(url).Target!.QuoteSourcePath.Should().Be(expected);
    }

    [Theory]
    [InlineData("https://github.com/StoreFeeder/x/pull/1")]
    [InlineData("https://github.com/StoreFeeder/x/issues/1")]
    public void AConversationHasNoOriginalToQuote(string url)
    {
        ReplyTargetFactory.Parse(url).Target!.QuoteSourcePath.Should().BeNull();
    }

    [Fact]
    public void OwnerAndRepoComeFromTheUrlNotAHardcodedOrg()
    {
        var parse = ReplyTargetFactory.Parse("https://github.com/someoneelse/theirrepo/pull/7#discussion_r1");

        parse.Target!.Owner.Should().Be("someoneelse");
        parse.Target.Repo.Should().Be("theirrepo");
        parse.Target.PostPath.Should().StartWith("repos/someoneelse/theirrepo/");
    }
}

public class PostingTests
{
    private static ReplyTarget Target(string url) => ReplyTargetFactory.Parse(url).Target!;

    private const string ThreadedUrl = "https://github.com/StoreFeeder/x/pull/1#discussion_r9";
    private const string CommentUrl = "https://github.com/StoreFeeder/x/pull/1#issuecomment-9";

    [Fact]
    public async Task PostingSendsTheBodyAsJsonToThePostPath()
    {
        var gh = new FakeGitHub();

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "hello **there**", dryRun: false, update: false);

        outcome.IsSuccess.Should().BeTrue();
        gh.Posts.Should().HaveCount(1);
        gh.Posts.Single().Path.Should().Be("repos/StoreFeeder/x/pulls/1/comments/9/replies");
        gh.Posts.Single().Json.Should().Be("""{"body":"hello **there**"}""");
    }

    [Fact]
    public async Task PostingReturnsTheHtmlUrlFromTheResponse()
    {
        var gh = new FakeGitHub();

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "body", dryRun: false, update: false);

        outcome.Url.Should().Be("https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3862433262",
            "html_url has to be read out of the real response, where it sits after body and _links");
    }

    [Fact]
    public async Task ADryRunPostsAbsolutelyNothing()
    {
        var gh = new FakeGitHub();

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "body", dryRun: true, update: false);

        outcome.IsSuccess.Should().BeTrue();
        gh.Calls.Should().BeEmpty("a dry run that quietly posts is the worst bug this tool could have");
        outcome.Message.Should().Contain("dry run");
    }

    [Fact]
    public async Task AFailedGhCallReportsFailureAndCarriesTheError()
    {
        var gh = new FakeGitHub { PostResult = new GhResult(1, "", Fixtures.NotFoundStderr) };

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "body", dryRun: false, update: false);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Message.Should().Contain("HTTP 404");
        outcome.Url.Should().BeNull();
    }

    [Fact]
    public async Task AFailedGhCallFallsBackToStdoutWhenStderrIsEmpty()
    {
        var gh = new FakeGitHub { PostResult = new GhResult(1, "gh said something on stdout", "") };

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "body", dryRun: false, update: false);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Message.Should().Contain("gh said something on stdout");
    }

    [Fact]
    public async Task ANonJsonResponseStillCountsAsSuccessWithNoUrl()
    {
        var gh = new FakeGitHub { PostResult = new GhResult(0, "not json", "") };

        var outcome = await Target(ThreadedUrl).SendAsync(gh, "body", dryRun: false, update: false);

        outcome.IsSuccess.Should().BeTrue();
        outcome.Url.Should().BeNull();
    }

    [Fact]
    public async Task QuotingReadsTheOriginalAndPrefixesIt()
    {
        var gh = new FakeGitHub();

        var body = await Target(CommentUrl).BuildQuotedBodyAsync(gh, "my answer");

        gh.GetPaths.Should().ContainSingle().Which.Should().Be("repos/StoreFeeder/x/issues/comments/9");
        body.Should().Contain("> @NeilRobinsonSF wrote:");
        body.Should().Contain("> original line one");
        body.Should().Contain("> original line two");
        body.Should().EndWith("my answer");
    }

    [Fact]
    public async Task QuotingTruncatesALongOriginalRatherThanRepeatingAllOfIt()
    {
        var longBody = string.Join("\\n", Enumerable.Range(1, 20).Select(i => $"line {i}"));
        var gh = new FakeGitHub
        {
            GetResult = new GhResult(0, $"{{\"user\":{{\"login\":\"neil\"}},\"body\":\"{longBody}\"}}", "")
        };

        var body = await Target(CommentUrl).BuildQuotedBodyAsync(gh, "my answer");

        body.Should().Contain("> line 5");
        body.Should().NotContain("> line 6");
        body.Should().Contain("> ...");
    }

    [Fact]
    public async Task AConversationCannotBeQuotedSoTheBodyIsUntouched()
    {
        var gh = new FakeGitHub();

        var body = await Target("https://github.com/StoreFeeder/x/pull/1").BuildQuotedBodyAsync(gh, "my answer");

        body.Should().Be("my answer");
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedQuoteFetchLeavesTheReplyIntactRatherThanBlockingIt()
    {
        var gh = new FakeGitHub { GetResult = new GhResult(1, "", "HTTP 404") };

        var body = await Target(CommentUrl).BuildQuotedBodyAsync(gh, "my answer");

        body.Should().Be("my answer");
    }

    [Fact]
    public async Task AQuoteSourceWithNoBodyFieldAtAllLeavesTheReplyIntact()
    {
        var gh = new FakeGitHub { GetResult = new GhResult(0, """{"user":{"login":"neil"}}""", "") };

        var body = await Target(CommentUrl).BuildQuotedBodyAsync(gh, "my answer");

        body.Should().Be("my answer");
    }

    [Fact]
    public async Task AReviewCarryingOnlyInlineCommentsHasAnEmptyBodyAndIsNotQuoted()
    {
        var gh = new FakeGitHub { GetResult = new GhResult(0, Fixtures.ReviewWithEmptyBody, "") };
        var reviewUrl = "https://github.com/StoreFeeder/sfclassic-service/pull/1501#pullrequestreview-5030033831";

        var body = await Target(reviewUrl).BuildQuotedBodyAsync(gh, "my answer");

        body.Should().Be("my answer", "a quote block of nothing but the '> @author wrote:' prefix is noise");
        body.Should().NotContain("wrote:");
    }
}

public class PluginTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    private string BodyFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"reply-test-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task AThreadedReplyIsPostedToTheReplyEndpoint()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        exit.Should().Be(0);
        gh.Posts.Single().Path.Should().Be("repos/StoreFeeder/x/pulls/1/comments/9/replies");
        gh.Posts.Single().Json.Should().Contain("the answer");
    }

    [Fact]
    public async Task QuotingIsOffUnlessAskedFor()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        gh.GetPaths.Should().BeEmpty("default is --quote=disable");
        gh.Posts.Single().Json.Should().NotContain("wrote:");
    }

    [Fact]
    public async Task QuoteEnableFetchesTheOriginal()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            "--quote=enable"
        ]);

        gh.GetPaths.Should().ContainSingle();
        gh.Posts.Single().Json.Should().Contain("wrote:");
    }

    [Fact]
    public async Task QuoteEnableOnAThreadedTargetIsIgnoredWithoutAFetch()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            "--quote=enable"
        ]);

        exit.Should().Be(0);
        gh.GetPaths.Should().BeEmpty("the thread already shows what is being answered");
        gh.Posts.Single().Json.Should().NotContain("wrote:");
    }

    [Theory]
    [InlineData("--quote=disable")]
    [InlineData("--quote=DISABLE")]
    public async Task QuoteCanBeTurnedOffExplicitly(string flag)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            flag
        ]);

        exit.Should().Be(0);
        gh.GetPaths.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--quote=yes")]
    [InlineData("--quote=true")]
    [InlineData("--quote=")]
    public async Task AnUnknownQuoteValueIsRefusedRatherThanTreatedAsOff(string flag)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            flag
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ADryRunThroughThePluginPostsNothing()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            "--dry-run"
        ]);

        exit.Should().Be(0);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AMissingBodyFileIsRefusedBeforeAnyCall()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg,
            "body=C:/tmp/definitely-not-here-9e8d7c.md"
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEmptyBodyFileIsRefused()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("   \n  ")}"
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnusableUrlIsRefusedBeforeAnyCall()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/releases/tag/v1",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("url=https://github.com/StoreFeeder/x/pull/1#discussion_r9")]
    [InlineData("body=whatever.md")]
    public async Task MissingRequiredArgumentsAreRefused(string onlyArg)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        (await plugin.RunAsync([onlyArg])).Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnrecognisedArgumentIsRefusedRatherThanIgnored()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}",
            "--force"
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AGhFailureSurfacesAsANonZeroExit()
    {
        var gh = new FakeGitHub { PostResult = new GhResult(1, "", "HTTP 403") };
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        exit.Should().Be(1);
    }

    [Fact]
    public async Task ThePostedBodyIsSignedByThePluginNotTheCaller()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        gh.Posts.Single().Json.Should().Contain("- Gavin, via claude-opus-5-5");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("model=")]
    [InlineData("model=   ")]
    [InlineData("model=claude\u2014opus")]
    [InlineData("model=123456789012345678901")]
    public async Task AMissingOrInvalidModelIsRefusedBeforeAnyCall(string? modelArg)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);
        var args = new List<string>
        {
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            $"body={BodyFile("the answer")}",
            "--quote=enable",
        };
        if (modelArg is not null)
        {
            args.Add(modelArg);
        }

        var exit = await plugin.RunAsync(args.ToArray());

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty("the quote fetch is a call too, and must not happen");
    }

    [Fact]
    public async Task ADryRunWithoutAModelIsRefused()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            $"body={BodyFile("the answer")}",
            "--dry-run"
        ]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ABodySignedWithAnotherModelIsPostedAsWritten()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer\n\n- Gavin, via gpt-6\n")}"
        ]);

        exit.Should().Be(0);
        var json = gh.Posts.Single().Json;
        json.Should().Contain("- Gavin, via gpt-6").And.NotContain("claude-opus-5-5");
    }

    [Fact]
    public async Task ACallerWhoSignedTheirOwnBodyDoesNotGetTwoSignatures()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer\n\n- Gavin, via claude-opus-5-5\n")}"
        ]);

        var json = gh.Posts.Single().Json;
        var first = json.IndexOf("Gavin, via ", StringComparison.Ordinal);
        json.IndexOf("Gavin, via ", first + 1, StringComparison.Ordinal)
            .Should().Be(-1, "the plugin must not double a signature the caller already wrote");
    }

    [Fact]
    public async Task TheSignatureGoesBelowTheQuoteNotAboveIt()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#issuecomment-9",
            Fixtures.ModelArg, $"body={BodyFile("my answer")}",
            "--quote=enable"
        ]);

        var json = gh.Posts.Single().Json;
        json.IndexOf("wrote:", StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("via claude-opus-5-5", StringComparison.Ordinal));
        json.IndexOf("my answer", StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("via claude-opus-5-5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADryRunIsStillSignedSoWhatYouReviewIsWhatWouldGoOut()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);
        var original = Console.Out;
        using var captured = new StringWriter();
        Console.SetOut(captured);

        try
        {
            await plugin.RunAsync([
                "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
                Fixtures.ModelArg, $"body={BodyFile("the answer")}",
                "--dry-run"
            ]);
        }
        finally
        {
            Console.SetOut(original);
        }

        captured.ToString().Should().Contain("the answer");
        captured.ToString().Should().Contain("the answer\n\n- Gavin, via claude-opus-5-5");
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public void ThePluginHasAParameterlessConstructorForTheLoader()
    {
        typeof(UpsertGitHubReplyPlugin).GetConstructor(Type.EmptyTypes)
            .Should().NotBeNull("PluginLoader uses Activator.CreateInstance");
    }

    [Fact]
    public void TheCommandAndHelpAreWiredUp()
    {
        var plugin = new UpsertGitHubReplyPlugin(new FakeGitHub());

        plugin.Command.Should().Be("upsert-github-reply");
        plugin.Description.Should().NotBeNullOrWhiteSpace();
        plugin.HelpText.Should().Contain("--quote=enable");
        plugin.HelpText.Should().Contain("--update");
        plugin.HelpText.Should().Contain("discussion_r");
        plugin.HelpText.Should().Contain("model=<model>");
    }
}

public class UpdateTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    private string BodyFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"reply-test-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task<FakeGitHub> Update(string url, params string[] extra)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);
        string[] args = ["url=" + url, Fixtures.ModelArg, $"body={BodyFile("the correction")}", "--update", .. extra];

        var exit = await plugin.RunAsync(args);

        exit.Should().Be(0);
        return gh;
    }

    [Fact]
    public async Task AnInlineReviewCommentIsPatchedInPlaceRatherThanRepliedTo()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/pull/1#discussion_r9");

        var write = gh.Writes.Single();
        write.Path.Should().Be("repos/StoreFeeder/x/pulls/comments/9");
        write.Method.Should().Be("PATCH");
        write.Path.Should().NotContain("replies", "--update corrects the comment, it does not answer it");
    }

    [Fact]
    public async Task AnIssueCommentIsPatchedAtItsOwnId()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/pull/1#issuecomment-9");

        var write = gh.Writes.Single();
        write.Path.Should().Be("repos/StoreFeeder/x/issues/comments/9");
        write.Method.Should().Be("PATCH");
    }

    [Fact]
    public async Task AnIssueUrlCommentIsPatchedTheSameWayAPullOneIs()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/issues/4#issuecomment-9");

        gh.Writes.Single().Path.Should().Be("repos/StoreFeeder/x/issues/comments/9");
    }

    [Fact]
    public async Task ASubmittedReviewIsReplacedWithPutBecauseThatIsTheOnlyVerbItsEndpointTakes()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/pull/1#pullrequestreview-9");

        var write = gh.Writes.Single();
        write.Path.Should().Be("repos/StoreFeeder/x/pulls/1/reviews/9");
        write.Method.Should().Be("PUT");
    }

    [Fact]
    public async Task ACommitCommentIsPatchedAtTheRepoLevelPath()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/commit/abc1234#commitcomment-9");

        var write = gh.Writes.Single();
        write.Path.Should().Be("repos/StoreFeeder/x/comments/9");
        write.Method.Should().Be("PATCH");
    }

    [Fact]
    public async Task TheReplacementBodyIsSigned()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/pull/1#discussion_r9");

        gh.Writes.Single().Json.Should().Contain("- Gavin, via claude-opus-5-5");
    }

    [Theory]
    [InlineData("https://github.com/StoreFeeder/x/pull/1")]
    [InlineData("https://github.com/StoreFeeder/x/issues/4")]
    public async Task AConversationUrlIsRefusedBecauseThereIsNoCommentToReplace(string url)
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([$"url={url}", Fixtures.ModelArg, $"body={BodyFile("the correction")}", "--update"]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task QuotingIsIgnoredUnderUpdateRatherThanQuotingTheCommentIntoItself()
    {
        var gh = await Update("https://github.com/StoreFeeder/x/pull/1#issuecomment-9", "--quote=enable");

        gh.GetPaths.Should().BeEmpty("nothing is fetched to quote");
        gh.Writes.Single().Json.Should().NotContain("wrote:");
    }

    [Fact]
    public async Task ADryRunUnderUpdateWritesNothing()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        var exit = await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the correction")}",
            "--update",
            "--dry-run"
        ]);

        exit.Should().Be(0);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutTheFlagTheSameUrlStillReplies()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertGitHubReplyPlugin(gh);

        await plugin.RunAsync([
            "url=https://github.com/StoreFeeder/x/pull/1#discussion_r9",
            Fixtures.ModelArg, $"body={BodyFile("the answer")}"
        ]);

        var write = gh.Writes.Single();
        write.Path.Should().Be("repos/StoreFeeder/x/pulls/1/comments/9/replies");
        write.Method.Should().Be("POST");
    }
}
