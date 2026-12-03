using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.UpsertPrComment.Tests;

public sealed class FakeGitHub : IGitHubRunner
{
    public List<string[]> Calls { get; } = [];

    public GhResult Result { get; set; } = new(0, "https://github.com/StoreFeeder/sfclassic/pull/9115#issuecomment-1", "");

    public Task<GhResult> RunAsync(IReadOnlyList<string> args)
    {
        Calls.Add(args.ToArray());
        return Task.FromResult(Result);
    }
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

public class UpsertPrCommentPluginTests
{
    private const string Model = "claude-opus-5-5";

    private static string[] Args(string body, string? commentId = null, string? model = Model)
    {
        var args = new List<string> { "repo=sfclassic", "pr=9115", $"body={body}" };

        if (model is not null)
            args.Add($"model={model}");

        if (commentId is not null)
            args.Add($"comment-id={commentId}");

        return args.ToArray();
    }

    private static string BodyOf(string[] call)
    {
        var flag = Array.IndexOf(call, "--body");
        if (flag >= 0)
            return call[flag + 1];

        var rawField = call[Array.IndexOf(call, "--raw-field") + 1];
        return rawField["body=".Length..];
    }

    [Fact]
    public async Task Creating_goes_through_gh_pr_comment_for_the_named_repo_and_pr()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer")));

        exit.Should().Be(0);
        gh.Calls.Should().ContainSingle();
        gh.Calls[0].Should().StartWith(["pr", "comment", "9115", "--repo", "StoreFeeder/sfclassic"]);
    }

    [Fact]
    public async Task Updating_patches_the_named_comment_instead_of_creating_a_second_one()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer"), commentId: "5327189834"));

        exit.Should().Be(0);
        gh.Calls.Should().ContainSingle();
        gh.Calls[0].Should().StartWith(
        [
            "api",
            "repos/StoreFeeder/sfclassic/issues/comments/5327189834",
            "--method",
            "PATCH",
        ]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("5327189834")]
    public async Task The_body_is_signed_on_both_paths(string? commentId)
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        await plugin.RunAsync(Args(files.Write("the answer"), commentId));

        BodyOf(gh.Calls[0]).Should().Be("the answer\n\n- Gavin, via claude-opus-5-5\n");
    }

    [Fact]
    public async Task A_caller_who_signed_their_own_body_does_not_get_two_signatures()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        await plugin.RunAsync(Args(files.Write("the answer\n\n- Gavin, via claude-opus-5-5\n")));

        BodyOf(gh.Calls[0]).Should().Be("the answer\n\n- Gavin, via claude-opus-5-5\n");
    }

    [Fact]
    public async Task A_body_signed_with_another_model_is_posted_as_written()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer\n\n- Gavin, via gpt-6\n")));

        exit.Should().Be(0);
        BodyOf(gh.Calls[0]).Should().Be("the answer\n\n- Gavin, via gpt-6\n");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("claude\u2014opus")]
    [InlineData("123456789012345678901")]
    public async Task A_missing_or_invalid_model_posts_nothing(string? model)
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer"), model: model));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_body_mentioning_an_agent_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("@copilot what do you reckon?")));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_body_file_posts_nothing()
    {
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(Path.Combine(Path.GetTempPath(), "gavin-test-absent.md")));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_argument_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(["repo=sfclassic", $"body={files.Write("the answer")}", $"model={Model}"]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_pr_that_is_not_a_number_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(
            ["repo=sfclassic", "pr=latest", $"body={files.Write("the answer")}", $"model={Model}"]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_comment_id_that_is_not_a_number_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer"), commentId: "mine"));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public void The_help_documents_model()
    {
        new UpsertPrCommentPlugin(new FakeGitHub()).HelpText.Should().Contain("model=<model>");
    }

    [Fact]
    public async Task A_failing_gh_call_is_reported_as_a_failure()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub { Result = new GhResult(1, "", "HTTP 404: Not Found") };
        var plugin = new UpsertPrCommentPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the answer")));

        exit.Should().Be(1);
    }
}
