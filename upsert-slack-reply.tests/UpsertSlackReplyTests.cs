using System.Text.Json;
using FluentAssertions;
using Gavin.Lib.Slack;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Plugins.UpsertSlackReply.Tests;

public sealed class FakeGetToken : IGetTokenRunner
{
    public const string Gavin = "U0GAVIN";
    public const string Channel = "C0123ABCD";
    public const string ThreadTs = "1789642121.073269";
    public const string NewTs = "1789642200.000100";

    public List<(string Grant, string Method, IReadOnlyList<KeyValuePair<string, string>> Parameters)> Calls { get; } = [];

    public List<(string Agent, string Reason, string Method, Dictionary<string, string> Form)> Writes { get; } = [];

    public Dictionary<string, Func<IReadOnlyList<KeyValuePair<string, string>>, GetTokenResult>> Answers { get; } = new()
    {
        ["auth.test"] = _ => Ok($$"""{"ok":true,"user_id":"{{Gavin}}"}"""),
    };

    public List<SlackMessageFixture> Messages { get; } = [new(ThreadTs, ThreadTs, "U0MARK", "Can you look at this?")];

    public GetTokenResult WriteResult { get; set; } = Ok($$"""{"ok":true,"channel":"{{Channel}}","ts":"{{NewTs}}"}""");

    public bool StoreWrites { get; set; } = true;

    public static GetTokenResult Ok(string json) => new(0, json + "\n", "");

    public Task<GetTokenResult> CallAsync(string grant, string method, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        Calls.Add((grant, method, parameters));

        if (Answers.TryGetValue(method, out var answer))
        {
            return Task.FromResult(answer(parameters));
        }

        if (method == "conversations.replies")
        {
            var wanted = parameters.Single(pair => pair.Key == "oldest").Value;
            var found = Messages.Where(message => message.Ts == wanted)
                .Select(message => new Dictionary<string, string> { ["ts"] = message.Ts, ["thread_ts"] = message.ThreadTs, ["user"] = message.User, ["text"] = message.Text });

            return Task.FromResult(Ok(JsonSerializer.Serialize(new { ok = true, messages = found })));
        }

        throw new InvalidOperationException("Unexpected call " + method);
    }

    public Task<GetTokenResult> WriteAsync(string agentName, string reason, string method, string formJson)
    {
        var form = JsonSerializer.Deserialize<Dictionary<string, string>>(formJson)!;
        Writes.Add((agentName, reason, method, form));

        if (StoreWrites && WriteResult.ExitCode == 0)
        {
            if (method == SlackApi.PostMethod)
            {
                Messages.Add(new SlackMessageFixture(NewTs, form["thread_ts"], Gavin, form["text"]));
            }
            else
            {
                var index = Messages.FindIndex(message => message.Ts == form["ts"]);
                Messages[index] = Messages[index] with { Text = form["text"] };
            }
        }

        return Task.FromResult(WriteResult);
    }
}

public sealed record SlackMessageFixture(string Ts, string ThreadTs, string User, string Text);

public sealed class PermalinkTests
{
    [Fact]
    public void A_message_link_names_the_channel_and_message_and_replies_in_its_thread()
    {
        var parse = SlackPermalinkParser.Parse("https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269");

        parse.IsRecognised.Should().BeTrue();
        parse.Link!.Channel.Should().Be("C0123ABCD");
        parse.Link.MessageTs.Should().Be("1789642121.073269");
        parse.Link.ThreadTs.Should().BeNull();
        parse.Link.ReplyThreadTs.Should().Be("1789642121.073269");
        parse.Link.NamesAThreadedReply.Should().BeFalse();
    }

    [Fact]
    public void A_thread_link_replies_in_the_thread_it_carries_not_under_the_reply()
    {
        var parse = SlackPermalinkParser.Parse(
            "https://storefeeder.slack.com/archives/C0123ABCD/p1789642200000100?thread_ts=1789642121.073269&cid=C0123ABCD");

        parse.IsRecognised.Should().BeTrue();
        parse.Link!.MessageTs.Should().Be("1789642200.000100");
        parse.Link.ThreadTs.Should().Be("1789642121.073269");
        parse.Link.ReplyThreadTs.Should().Be("1789642121.073269");
        parse.Link.NamesAThreadedReply.Should().BeTrue();
    }

    [Fact]
    public void A_permalink_is_rebuilt_for_a_reply_and_for_a_parent()
    {
        var link = SlackPermalinkParser.Parse("https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269").Link!;

        link.PermalinkFor("1789642200.000100", "1789642121.073269")
            .Should().Be("https://storefeeder.slack.com/archives/C0123ABCD/p1789642200000100?thread_ts=1789642121.073269&cid=C0123ABCD");
        link.PermalinkFor("1789642121.073269", "1789642121.073269")
            .Should().Be("https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269");
    }

    [Theory]
    [InlineData("  https://storefeeder.slack.com/archives/c0123abcd/p1789642121073269/  ")]
    [InlineData("https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269?thread_ts=&cid=C0123ABCD")]
    public void Tolerated_shapes_parse_to_the_same_message(string url)
    {
        var parse = SlackPermalinkParser.Parse(url);

        parse.IsRecognised.Should().BeTrue();
        parse.Link!.Channel.Should().Be("C0123ABCD");
        parse.Link.MessageTs.Should().Be("1789642121.073269");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269")]
    [InlineData("https://example.com/archives/C0123ABCD/p1789642121073269")]
    [InlineData("https://storefeeder.slack.com/archives/C0123ABCD")]
    [InlineData("https://storefeeder.slack.com/archives/C0123ABCD/p123")]
    [InlineData("https://storefeeder.slack.com/archives/C0123ABCD/pabc")]
    [InlineData("https://storefeeder.slack.com/client/T01/C0123ABCD")]
    [InlineData("https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269?thread_ts=nonsense")]
    public void An_unusable_url_is_rejected_with_a_reason(string url)
    {
        var parse = SlackPermalinkParser.Parse(url);

        parse.IsRecognised.Should().BeFalse();
        parse.Link.Should().BeNull();
        parse.Message.Should().NotBeNullOrWhiteSpace();
    }
}

public sealed class MrkdwnTests
{
    [Theory]
    [InlineData("**bold** and __bold__", "*bold* and *bold*")]
    [InlineData("*italic* and _italic_", "_italic_ and _italic_")]
    [InlineData("~~gone~~", "~gone~")]
    [InlineData("`a < b`", "`a &lt; b`")]
    [InlineData("Tom & Jerry <script>", "Tom &amp; Jerry &lt;script&gt;")]
    [InlineData("[the PR](https://github.com/x/y/pull/1)", "<https://github.com/x/y/pull/1|the PR>")]
    [InlineData("<https://example.com/a?b=1&c=2>", "<https://example.com/a?b=1&amp;c=2>")]
    [InlineData("[a | b](https://example.com)", "a | b (<https://example.com>)")]
    [InlineData("# Heading", "*Heading*")]
    [InlineData("one\ntwo", "one two")]
    [InlineData("<@U123> and <!channel>", "&lt;@U123&gt; and &lt;!channel&gt;")]
    public void Inline_markdown_becomes_mrkdwn(string markdown, string expected)
    {
        SlackMrkdwn.FromMarkdown(markdown).Should().Be(expected);
    }

    [Fact]
    public void Blocks_lists_quotes_and_code_keep_their_shape()
    {
        const string markdown = "First para.\n\n- one\n- two\n  - nested\n\n3. three\n4. four\n\n> quoted\n\n```csharp\nif (a < b) { }\n```\n";

        SlackMrkdwn.FromMarkdown(markdown).Should().Be(
            "First para.\n\n"
            + "• one\n• two\n    • nested\n\n"
            + "3. three\n4. four\n\n"
            + "> quoted\n\n"
            + "```\nif (a &lt; b) { }\n```");
    }
}

public static class Signing
{
    public const string ModelArg = "model=claude-opus-5-5";

    public const string SignedAs = "- Gavin, via claude-opus-5-5";

    public static readonly ModelName Model = ModelName.Parse("claude-opus-5-5").Model!;
}

public sealed class TextTests
{
    private const string SignedAs = Signing.SignedAs;

    [Fact]
    public void The_text_is_signed_once()
    {
        var signed = UpsertSlackReplyPlugin.BuildText("Thanks Mark.", Signing.Model);

        signed.Text.Should().Be("Thanks Mark.\n\n" + SignedAs);
        signed.Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Thanks Mark.\n\n- Gavin, via claude-opus-5-5\n")]
    [InlineData("Thanks Mark.\n\n-- Gavin, via claude-opus-5-5")]
    public void A_body_already_signed_is_not_signed_twice_and_the_signature_is_not_a_bullet(string markdown)
    {
        var text = UpsertSlackReplyPlugin.BuildText(markdown, Signing.Model).Text;

        text.Should().EndWith("Gavin, via claude-opus-5-5");
        text.Split("Gavin, via ").Should().HaveCount(2);
        text.Should().NotContain(SlackMrkdwn.Bullet);
    }

    [Fact]
    public void The_help_documents_model()
    {
        new UpsertSlackReplyPlugin(new FakeGetToken(), TextWriter.Null, TextWriter.Null).HelpText.Should().Contain("model=<model>");
    }

    [Fact]
    public void A_body_signed_with_another_model_is_kept_as_written_and_warned()
    {
        var signed = UpsertSlackReplyPlugin.BuildText("Thanks Mark.\n\n- Gavin, via gpt-6\n", Signing.Model);

        signed.Text.Should().Be("Thanks Mark.\n\n- Gavin, via gpt-6");
        signed.Warnings.Should().ContainSingle().Which.Should().Contain("gpt-6");
    }
}

public sealed class RunTests : IDisposable
{
    private const string MessageUrl = "https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269";
    private const string Grant = "11111111-2222-3333-4444-555555555555";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "slack-reply-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGetToken _getToken = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public RunTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private string Body(string markdown)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".md");
        File.WriteAllText(path, markdown);
        return path;
    }

    private const string SignedAs = Signing.SignedAs;

    private Task<int> Run(params string[] args) => RunWithoutDefaultModel([Signing.ModelArg, .. args]);

    private Task<int> RunWithoutDefaultModel(params string[] args) => new UpsertSlackReplyPlugin(_getToken, _out, _err).RunAsync(args);

    private static string ReplyUrlFor(string ts) =>
        $"https://storefeeder.slack.com/archives/C0123ABCD/p{ts.Replace(".", "")}?thread_ts={FakeGetToken.ThreadTs}&cid=C0123ABCD";

    [Fact]
    public async Task A_reply_lands_in_the_thread_signed_and_is_confirmed_by_reading_it_back()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("Looks **good**, merging.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed, _err.ToString());
        var write = _getToken.Writes.Should().ContainSingle().Subject;
        write.Method.Should().Be("chat.postMessage");
        write.Form.Should().Equal(new Dictionary<string, string>
        {
            ["channel"] = FakeGetToken.Channel,
            ["thread_ts"] = FakeGetToken.ThreadTs,
            ["text"] = "Looks *good*, merging.\n\n" + SignedAs,
        });
        write.Agent.Should().Be(UpsertSlackReplyPlugin.DefaultAgentName);
        _getToken.Calls.Select(call => call.Method).Should().Equal("auth.test", "conversations.replies", "conversations.replies");
        _getToken.Calls.Should().OnlyContain(call => call.Grant == Grant);
        _getToken.Calls[^1].Parameters.Should().Contain(new KeyValuePair<string, string>("oldest", FakeGetToken.NewTs));
        _out.ToString().Should().Contain(ReplyUrlFor(FakeGetToken.NewTs)).And.Contain("Done:");
    }

    [Fact]
    public async Task A_thread_link_replies_in_the_parent_thread()
    {
        _getToken.Messages.Add(new SlackMessageFixture("1789642150.000001", FakeGetToken.ThreadTs, "U0MARK", "a reply"));

        var code = await Run($"url={ReplyUrlFor("1789642150.000001")}", $"body={Body("Answer.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed, _err.ToString());
        _getToken.Writes.Single().Form["thread_ts"].Should().Be(FakeGetToken.ThreadTs);
    }

    [Fact]
    public async Task A_dry_run_prints_the_exact_signed_text_and_makes_no_call_at_all()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("Looks **good**.")}", "--dry-run");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
        _out.ToString().Should().Contain("Looks *good*.\n\n" + SignedAs).And.Contain("C0123ABCD").And.Contain(FakeGetToken.ThreadTs);
    }

    [Fact]
    public async Task A_dry_run_update_makes_no_call_either()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("Fixed.")}", "--dry-run", "--update", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
        _out.ToString().Should().Contain("chat.update");
    }

    public static TheoryData<string, string[]> RefusedArguments => new()
    {
        { "no url", ["body={body}", "--grant=g"] },
        { "no body", [$"url={MessageUrl}", "--grant=g"] },
        { "no grant", [$"url={MessageUrl}", "body={body}"] },
        { "unknown argument", [$"url={MessageUrl}", "body={body}", "--grant=g", "--quote=enable"] },
        { "missing body file", [$"url={MessageUrl}", "body=C:/definitely/not/here.md", "--grant=g"] },
        { "not a permalink", ["url=https://storefeeder.slack.com/archives/C0123ABCD", "body={body}", "--grant=g"] },
        { "empty agent", [$"url={MessageUrl}", "body={body}", "--grant=g", "agent="] },
    };

    [Theory]
    [InlineData(null, false)]
    [InlineData("model=", false)]
    [InlineData("model=   ", false)]
    [InlineData("model=claude\u2014opus", false)]
    [InlineData("model=123456789012345678901", false)]
    [InlineData(null, true)]
    [InlineData("model=claude\u2014opus", true)]
    public async Task A_missing_or_invalid_model_is_refused_with_no_slack_call(string? modelArg, bool dryRun)
    {
        var args = new List<string> { $"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}" };
        if (modelArg is not null)
        {
            args.Add(modelArg);
        }

        if (dryRun)
        {
            args.Add("--dry-run");
        }

        var code = await RunWithoutDefaultModel(args.ToArray());

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
        _err.ToString().Should().Contain("model=");
        _out.ToString().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RefusedArguments))]
    public async Task A_bad_argument_is_refused_with_no_slack_call(string because, string[] args)
    {
        var body = Body("Fine.");

        var code = await Run(args.Select(arg => arg.Replace("{body}", body)).ToArray());

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent, because);
        _getToken.Calls.Should().BeEmpty(because);
        _getToken.Writes.Should().BeEmpty(because);
        _err.ToString().Should().NotBeEmpty(because);
    }

    [Fact]
    public async Task An_empty_body_is_refused_with_no_slack_call()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("  \n")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task An_em_dash_is_refused_with_no_slack_call()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("This " + EmDashGuard.EmDash + " that.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("em dash");
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_blocked_mention_is_refused_with_no_slack_call()
    {
        var code = await Run($"url={MessageUrl}", $"body={Body("Asking @copilot to look.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("@copilot");
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_grant_that_cannot_read_stops_before_any_write()
    {
        _getToken.Answers["auth.test"] = _ => new GetTokenResult(3, "", "That grant expired.");

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("That grant expired.");
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_thread_that_cannot_be_found_stops_before_any_write()
    {
        _getToken.Messages.Clear();

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_approval_reports_nothing_posted()
    {
        _getToken.WriteResult = new GetTokenResult(3, "", "Denied.");

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("Not posted").And.Contain("Denied.");
        _getToken.Calls.Select(call => call.Method).Should().Equal("auth.test", "conversations.replies");
    }

    [Fact]
    public async Task Slack_refusing_the_write_reports_its_error_and_the_missing_scope()
    {
        _getToken.WriteResult = FakeGetToken.Ok("""{"ok":false,"error":"missing_scope","needed":"chat:write"}""");

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("missing_scope").And.Contain("chat:write");
    }

    [Fact]
    public async Task Slack_saying_ok_is_not_taken_as_proof()
    {
        _getToken.StoreWrites = false;

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitSentButUnconfirmed);
        _err.ToString().Should().Contain("retry may post twice");
        _out.ToString().Should().NotContain("Done:");
    }

    [Fact]
    public async Task A_read_back_in_the_wrong_thread_is_not_confirmed()
    {
        _getToken.StoreWrites = false;
        _getToken.Messages.Add(new SlackMessageFixture(FakeGetToken.NewTs, "1700000000.000001", FakeGetToken.Gavin, "Fine."));

        var code = await Run($"url={MessageUrl}", $"body={Body("Fine.")}", $"--grant={Grant}");

        code.Should().Be(UpsertSlackReplyPlugin.ExitSentButUnconfirmed);
    }

    [Fact]
    public async Task Update_replaces_gavins_own_message_and_confirms_the_new_text()
    {
        const string ownTs = "1789642150.000001";
        _getToken.Messages.Add(new SlackMessageFixture(ownTs, FakeGetToken.ThreadTs, FakeGetToken.Gavin, "Old text."));

        var code = await Run($"url={ReplyUrlFor(ownTs)}", $"body={Body("New text.")}", $"--grant={Grant}", "--update");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed, _err.ToString());
        var write = _getToken.Writes.Should().ContainSingle().Subject;
        write.Method.Should().Be("chat.update");
        write.Form.Should().Equal(new Dictionary<string, string>
        {
            ["channel"] = FakeGetToken.Channel,
            ["ts"] = ownTs,
            ["text"] = "New text.\n\n" + SignedAs,
        });
        _out.ToString().Should().Contain("Done: replaced");
    }

    [Fact]
    public async Task Update_refuses_someone_elses_message_with_no_write()
    {
        const string marksTs = "1789642150.000001";
        _getToken.Messages.Add(new SlackMessageFixture(marksTs, FakeGetToken.ThreadTs, "U0MARK", "Mark's words."));

        var code = await Run($"url={ReplyUrlFor(marksTs)}", $"body={Body("Overwrite.")}", $"--grant={Grant}", "--update");

        code.Should().Be(UpsertSlackReplyPlugin.ExitNothingSent);
        _err.ToString().Should().Contain("U0MARK").And.Contain("not to you");
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_of_a_top_level_message_reads_it_from_its_own_thread()
    {
        _getToken.Messages[0] = _getToken.Messages[0] with { User = FakeGetToken.Gavin };

        var code = await Run($"url={MessageUrl}", $"body={Body("Edited.")}", $"--grant={Grant}", "--update");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed, _err.ToString());
        _getToken.Writes.Single().Form["ts"].Should().Be(FakeGetToken.ThreadTs);
    }

    [Fact]
    public async Task Update_with_the_same_text_writes_nothing()
    {
        const string ownTs = "1789642150.000001";
        _getToken.Messages.Add(new SlackMessageFixture(ownTs, FakeGetToken.ThreadTs, FakeGetToken.Gavin, "Same.\n\n" + SignedAs));

        var code = await Run($"url={ReplyUrlFor(ownTs)}", $"body={Body("Same.")}", $"--grant={Grant}", "--update");

        code.Should().Be(UpsertSlackReplyPlugin.ExitConfirmed);
        _getToken.Writes.Should().BeEmpty();
        _out.ToString().Should().Contain("Nothing to change");
    }

    [Fact]
    public async Task Update_whose_text_does_not_read_back_is_not_confirmed()
    {
        const string ownTs = "1789642150.000001";
        _getToken.Messages.Add(new SlackMessageFixture(ownTs, FakeGetToken.ThreadTs, FakeGetToken.Gavin, "Old."));
        _getToken.StoreWrites = false;

        var code = await Run($"url={ReplyUrlFor(ownTs)}", $"body={Body("New.")}", $"--grant={Grant}", "--update");

        code.Should().Be(UpsertSlackReplyPlugin.ExitSentButUnconfirmed);
    }
}
