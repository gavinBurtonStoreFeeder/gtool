using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.PostPr.Tests;

public sealed class FakeGitHub : IGitHubRunner
{
    public List<(string Path, string Json)> Calls { get; } = [];

    public GhResult Result { get; set; } = new(0, "{}", "");

    public Task<GhResult> PostJsonAsync(string apiPath, string json)
    {
        Calls.Add((apiPath, json));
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

public class InlineCommentFileTests
{
    [Fact]
    public void Parses_a_single_line_comment()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:123
            The unit here is grams, not kilograms.
            """);

        parsed.IsValid.Should().BeTrue();
        parsed.Comments.Should().ContainSingle();

        var c = parsed.Comments[0];
        c.Path.Should().Be("src/Foo.cs");
        c.Line.Should().Be(123);
        c.StartLine.Should().BeNull();
        c.Side.Should().Be("RIGHT", "an added line is on the post-image side, which is the common case");
        c.Body.Should().Be("The unit here is grams, not kilograms.");
    }

    [Fact]
    public void Parses_several_comments_in_order()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/A.cs:10
            first

            ## src/B.cs:20
            second

            ## src/C.cs:30
            third
            """);

        parsed.IsValid.Should().BeTrue();
        parsed.Comments.Select(c => c.Path).Should().Equal("src/A.cs", "src/B.cs", "src/C.cs");
        parsed.Comments.Select(c => c.Line).Should().Equal(10, 20, 30);
        parsed.Comments.Select(c => c.Body).Should().Equal("first", "second", "third");
    }

    [Fact]
    public void Parses_a_line_range()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:45-52
            This whole block repeats what the method name says.
            """);

        parsed.IsValid.Should().BeTrue();
        var c = parsed.Comments[0];
        c.StartLine.Should().Be(45);
        c.Line.Should().Be(52, "GitHub anchors a multi-line comment at the END of the range");
    }

    [Fact]
    public void Parses_an_explicit_side()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:60 LEFT
            This line was removed but the caller still needs it.
            """);

        parsed.IsValid.Should().BeTrue();
        parsed.Comments[0].Side.Should().Be("LEFT");
    }

    [Fact]
    public void Keeps_markdown_and_blank_lines_inside_a_body()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:1
            Line one.

            - a bullet
            - another

            Closing line.

            ## src/Bar.cs:2
            next
            """);

        parsed.IsValid.Should().BeTrue();
        parsed.Comments[0].Body.Should().Be("""
            Line one.

            - a bullet
            - another

            Closing line.
            """);
    }

    [Fact]
    public void A_markdown_heading_inside_a_body_is_body_not_a_header()
    {
        // A quoted heading must not split one comment into two mis-anchored ones.
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:1
            The comment below restates the signature.

            ## Suggested replacement
            Delete it.
            """);

        parsed.IsValid.Should().BeTrue();
        parsed.Comments.Should().ContainSingle();
        parsed.Comments[0].Body.Should().Contain("## Suggested replacement");
    }

    [Fact]
    public void Handles_crlf_line_endings()
    {
        var parsed = InlineCommentFile.Parse("## src/Foo.cs:7\r\nbody line one\r\nbody line two\r\n");

        parsed.IsValid.Should().BeTrue();
        parsed.Comments[0].Body.Should().Be("body line one\nbody line two");
    }

    [Fact]
    public void Rejects_text_before_the_first_header()
    {
        // Silently dropping it would lose a reviewer's comment because of one mistyped header.
        var parsed = InlineCommentFile.Parse("""
            I forgot the header.

            ## src/Foo.cs:1
            body
            """);

        parsed.IsValid.Should().BeFalse();
        parsed.Errors.Should().ContainSingle().Which.Should().Contain("line 1");
    }

    [Fact]
    public void Rejects_a_header_with_no_body()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:1

            ## src/Bar.cs:2
            body
            """);

        parsed.IsValid.Should().BeFalse();
        parsed.Errors.Should().ContainSingle().Which.Should().Contain("src/Foo.cs:1");
    }

    [Fact]
    public void Rejects_an_empty_file()
    {
        InlineCommentFile.Parse("   \n \n").IsValid.Should().BeFalse();
    }

    [Fact]
    public void Rejects_a_non_positive_line_number()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:0
            body
            """);

        parsed.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Rejects_a_range_that_does_not_ascend()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:52-45
            body
            """);

        parsed.IsValid.Should().BeFalse();
        parsed.Errors.Should().ContainSingle().Which.Should().Contain("52");
    }

    [Fact]
    public void Reports_every_bad_header_not_just_the_first()
    {
        var parsed = InlineCommentFile.Parse("""
            ## src/Foo.cs:0
            body

            ## src/Bar.cs:9-2
            body
            """);

        parsed.IsValid.Should().BeFalse();
        parsed.Errors.Should().HaveCount(2);
    }
}

public class ReviewPayloadTests
{
    [Theory]
    [InlineData("approve", "APPROVE")]
    [InlineData("request-changes", "REQUEST_CHANGES")]
    [InlineData("comment", "COMMENT")]
    public void Maps_state_to_the_api_event_name(string state, string expected) =>
        ReviewPayload.EventFor(state).Should().Be(expected);

    [Fact]
    public void Rejects_an_unknown_state() =>
        ReviewPayload.EventFor("lgtm").Should().BeNull();

    [Fact]
    public void Omits_the_comments_key_entirely_when_there_are_none()
    {
        var json = ReviewPayload.Build("summary", "approve", []);

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("body").GetString().Should().Be("summary");
        doc.RootElement.GetProperty("event").GetString().Should().Be("APPROVE");
        doc.RootElement.TryGetProperty("comments", out _).Should().BeFalse(
            "an empty comments array is not the same thing as no inline comments");
    }

    [Fact]
    public void Writes_a_single_line_comment_without_a_start_line()
    {
        var json = ReviewPayload.Build("summary", "comment",
            [new InlineComment("src/Foo.cs", 123, null, "RIGHT", "the body")]);

        using var doc = JsonDocument.Parse(json);
        var c = doc.RootElement.GetProperty("comments")[0];
        c.GetProperty("path").GetString().Should().Be("src/Foo.cs");
        c.GetProperty("line").GetInt32().Should().Be(123);
        c.GetProperty("side").GetString().Should().Be("RIGHT");
        c.GetProperty("body").GetString().Should().Be("the body");
        c.TryGetProperty("start_line", out _).Should().BeFalse();
    }

    [Fact]
    public void Writes_start_line_and_start_side_for_a_range()
    {
        var json = ReviewPayload.Build("summary", "comment",
            [new InlineComment("src/Foo.cs", 52, 45, "RIGHT", "the body")]);

        using var doc = JsonDocument.Parse(json);
        var c = doc.RootElement.GetProperty("comments")[0];
        c.GetProperty("start_line").GetInt32().Should().Be(45);
        c.GetProperty("line").GetInt32().Should().Be(52);
        c.GetProperty("start_side").GetString().Should().Be("RIGHT");
    }

    [Fact]
    public void Leaves_markdown_punctuation_legible_rather_than_escaping_it()
    {
        // Never embedded in HTML, so escaping backticks only makes --dry-run unreadable.
        var json = ReviewPayload.Build("use `&mdash;` not U+2014, and <em> tags", "comment", []);

        json.Should().Contain("`&mdash;`");
        json.Should().NotContain("\\u0060");
        json.Should().NotContain("\\u0026");
    }

    [Fact]
    public void Escapes_a_body_containing_quotes_and_newlines()
    {
        const string awkward = "He said \"no\".\nThen a backslash: \\ and a brace: {}";

        var json = ReviewPayload.Build(awkward, "comment",
            [new InlineComment("src/Foo.cs", 1, null, "RIGHT", awkward)]);

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("body").GetString().Should().Be(awkward);
        doc.RootElement.GetProperty("comments")[0].GetProperty("body").GetString().Should().Be(awkward);
    }
}

public class MentionGateTests
{
    private static InlineComment Comment(string path, int line, string body) =>
        new(path, line, null, "RIGHT", body);

    [Fact]
    public void Finds_nothing_in_a_clean_review() =>
        MentionGate.Scan("All good, @kkolodzi.", [Comment("a.cs", 1, "Nice.")])
            .Should().BeEmpty();

    [Fact]
    public void Reports_every_mention_in_the_summary_not_just_the_first()
    {
        var findings = MentionGate.Scan("@copilot and @codex, thoughts?", []);

        findings.Should().ContainSingle();
        findings[0].Location.Should().Be("summary");
        findings[0].Mentions.Should().Equal("@copilot", "@codex");
    }

    [Fact]
    public void Reports_the_summary_and_every_offending_comment_in_one_pass()
    {
        var findings = MentionGate.Scan("@claude look here", [
            Comment("a.cs", 10, "clean"),
            Comment("b.cs", 20, "@copilot check this"),
            Comment("c.cs", 30, "also clean"),
            Comment("d.cs", 40, "@codex and @claude-code too"),
        ]);

        findings.Select(f => f.Location).Should().Equal(
            "summary", "b.cs:20", "d.cs:40");
        findings[2].Mentions.Should().Equal("@codex", "@claude-code");
    }

    [Fact]
    public void Reports_a_comment_even_when_the_summary_is_clean()
    {
        var findings = MentionGate.Scan("perfectly fine", [Comment("a.cs", 7, "@copilot?")]);

        findings.Should().ContainSingle();
        findings[0].Location.Should().Be("a.cs:7");
    }

    [Fact]
    public void Lists_a_repeated_mention_once()
    {
        var findings = MentionGate.Scan("@copilot @copilot @copilot", []);

        findings[0].Mentions.Should().Equal("@copilot");
    }

    [Fact]
    public void Labels_a_range_comment_with_its_full_span()
    {
        var findings = MentionGate.Scan("clean",
            [new InlineComment("a.cs", 52, 45, "RIGHT", "@copilot")]);

        findings[0].Location.Should().Be("a.cs:45-52");
    }
}

public class PostCodeReviewPluginTests
{
    private const string Model = "claude-opus-5-5";

    private static string[] Args(string body, string? comments = null, bool dryRun = false, string? model = Model)
    {
        var args = new List<string>
        {
            "repo=sfclassic",
            "pr=9115",
            $"path={body}",
            "state=comment",
        };

        if (model is not null)
            args.Add($"model={model}");

        if (comments is not null)
            args.Add($"comments={comments}");

        if (dryRun)
            args.Add("--dry-run");

        return args.ToArray();
    }

    [Fact]
    public async Task Posts_to_the_reviews_endpoint_for_the_named_repo_and_pr()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the summary")));

        exit.Should().Be(0);
        gh.Calls.Should().ContainSingle();
        gh.Calls[0].Path.Should().Be("repos/StoreFeeder/sfclassic/pulls/9115/reviews");
    }

    [Fact]
    public async Task Sends_the_summary_and_the_inline_comments_in_one_call()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var comments = files.Write("""
            ## src/A.cs:10
            first note

            ## src/B.cs:20-25
            second note
            """);

        var exit = await plugin.RunAsync(Args(files.Write("the summary"), comments));

        exit.Should().Be(0);
        gh.Calls.Should().ContainSingle("the summary and its inline comments must land atomically");

        using var doc = JsonDocument.Parse(gh.Calls[0].Json);
        doc.RootElement.GetProperty("body").GetString().Should().Be("the summary\n\n- Gavin, via claude-opus-5-5\n");
        doc.RootElement.GetProperty("comments").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task A_dry_run_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the summary"), dryRun: true));

        exit.Should().Be(0);
        gh.Calls.Should().BeEmpty("a dry run that quietly posts is the worst bug this tool could have");
    }

    [Fact]
    public async Task A_dry_run_prints_the_summary_signed_with_the_model()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);
        var captured = new StringWriter();
        var original = Console.Out;
        Console.SetOut(captured);

        try
        {
            await plugin.RunAsync(Args(files.Write("the summary"), dryRun: true));
        }
        finally
        {
            Console.SetOut(original);
        }

        captured.ToString().Should().Contain(@"the summary\n\n- Gavin, via claude-opus-5-5\n");
        gh.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("claude\u2014opus", false)]
    [InlineData("123456789012345678901", false)]
    [InlineData(null, true)]
    [InlineData("claude\u2014opus", true)]
    public async Task A_missing_or_invalid_model_posts_nothing(string? model, bool dryRun)
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the summary"), dryRun: dryRun, model: model));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unparseable_comments_file_posts_nothing_at_all()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var comments = files.Write("I forgot the header entirely.");

        var exit = await plugin.RunAsync(Args(files.Write("the summary"), comments));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty(
            "posting the summary alone would leave a review that promises inline comments it does not have");
    }

    [Fact]
    public async Task A_missing_comments_file_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(
            Args(files.Write("the summary"), Path.Combine(Path.GetTempPath(), "definitely-not-here.md")));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("copilot")]
    [InlineData("github-copilot")]
    [InlineData("claude")]
    [InlineData("claude-code")]
    [InlineData("codex")]
    [InlineData("chatgpt-codex-connector")]
    public async Task A_blocked_mention_in_the_summary_posts_nothing(string agent)
    {
        // Every name on the configured list, not just copilot.
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write($"Nice work. @{agent} what do you reckon?")));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_blocked_mention_is_refused_even_on_a_dry_run()
    {
        // A preview that passes gets posted for real next.
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("@copilot thoughts?"), dryRun: true));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_ordinary_mention_of_a_colleague_is_left_alone()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("@kkolodzi this matches what you described.")));

        exit.Should().Be(0);
        gh.Calls.Should().ContainSingle("the guard blocks agents, not people");
    }

    [Fact]
    public async Task Mentions_scattered_across_the_summary_and_several_comments_all_fail_one_call()
    {
        // The point of the gate: one run tells you every place to fix, rather than one per retry.
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var comments = files.Write("""
            ## src/A.cs:10
            @copilot have a look

            ## src/B.cs:20
            this one is fine

            ## src/C.cs:30
            @codex too
            """);

        var exit = await plugin.RunAsync(Args(files.Write("@claude start here"), comments));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_blocked_mention_in_an_inline_comment_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var comments = files.Write("""
            ## src/A.cs:10
            @copilot could you take a look at this one
            """);

        var exit = await plugin.RunAsync(Args(files.Write("the summary"), comments));

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty("the guard has to cover inline bodies, not just the summary");
    }

    [Fact]
    public async Task A_failing_gh_call_is_reported_as_a_failure()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub { Result = new GhResult(1, "", "HTTP 422: line must be part of the diff") };
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the summary")));

        exit.Should().Be(1);
    }

    [Fact]
    public async Task An_invalid_state_posts_nothing()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(
            ["repo=sfclassic", "pr=9115", $"path={files.Write("b")}", "state=lgtm"]);

        exit.Should().Be(1);
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public void The_help_documents_model()
    {
        new PostPrPlugin(new FakeGitHub()).HelpText.Should().Contain("model=<model>");
    }

    [Fact]
    public async Task The_summary_is_signed()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        await plugin.RunAsync(Args(files.Write("the summary")));

        gh.Calls[0].Json.Should().Contain("- Gavin, via claude-opus-5-5");
    }

    [Fact]
    public async Task A_summary_that_is_already_signed_is_not_signed_twice()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        await plugin.RunAsync(Args(files.Write("the summary\n\n- Gavin, via claude-opus-5-5\n")));

        SignatureCount(gh.Calls[0].Json).Should().Be(1);
    }

    [Fact]
    public async Task A_summary_signed_with_another_model_is_posted_as_written()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var exit = await plugin.RunAsync(Args(files.Write("the summary\n\n- Gavin, via gpt-6\n")));

        exit.Should().Be(0);
        using var doc = JsonDocument.Parse(gh.Calls[0].Json);
        doc.RootElement.GetProperty("body").GetString().Should().Be("the summary\n\n- Gavin, via gpt-6\n");
    }

    [Fact]
    public async Task Inline_comments_are_left_unsigned()
    {
        using var files = new TempFiles();
        var gh = new FakeGitHub();
        var plugin = new PostPrPlugin(gh);

        var comments = files.Write("""
            ## src/A.cs:10
            first note
            """);

        await plugin.RunAsync(Args(files.Write("the summary"), comments));

        SignatureCount(gh.Calls[0].Json).Should().Be(1, "a signature per inline comment is noise");
    }

    private static int SignatureCount(string json)
    {
        var count = 0;
        var index = json.IndexOf("Gavin, via ", StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = json.IndexOf("Gavin, via ", index + 1, StringComparison.Ordinal);
        }

        return count;
    }
}
