using System.Text.Json;
using FluentAssertions;
using Gavin.Lib.Slack;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Plugins.SendSlackDm.Tests;

public sealed class FakeGetToken : IGetTokenRunner
{
    public const string Gavin = "U0GAVIN";
    public const string Mark = "U0MARK";
    public const string MarkDm = "D0MARKDM";
    public const string NewTs = "1789642200.000100";
    public const string Permalink = "https://storefeeder.slack.com/archives/D0MARKDM/p1789642200000100";

    public List<(string Grant, string Method, IReadOnlyList<KeyValuePair<string, string>> Parameters)> Calls { get; } = [];

    public List<(string Agent, string Reason, string Method, Dictionary<string, string> Form)> Writes { get; } = [];

    public Dictionary<string, object> Users { get; } = new()
    {
        [Mark] = new { id = Mark, name = "mark.smith", real_name = "Mark Smith", deleted = false, is_bot = false },
    };

    public List<List<object>> ImPages { get; } =
    [
        [new { id = "D0OTHER", user = "U0OTHER" }, new { id = MarkDm, user = Mark }],
    ];

    public Dictionary<string, Func<IReadOnlyList<KeyValuePair<string, string>>, GetTokenResult>> Answers { get; } = new()
    {
        ["auth.test"] = _ => Ok($$"""{"ok":true,"user_id":"{{Gavin}}"}"""),
        ["chat.getPermalink"] = _ => Ok($$"""{"ok":true,"permalink":"{{Permalink}}"}"""),
    };

    public List<(string Channel, string Ts, string User, string Text)> Messages { get; } = [];

    public GetTokenResult WriteResult { get; set; } = Ok($$"""{"ok":true,"channel":"{{MarkDm}}","ts":"{{NewTs}}"}""");

    public string StoredAuthor { get; set; } = Gavin;

    public static GetTokenResult Ok(string json) => new(0, json + "\n", "");

    public Task<GetTokenResult> CallAsync(string grant, string method, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        Calls.Add((grant, method, parameters));

        if (Answers.TryGetValue(method, out var answer))
        {
            return Task.FromResult(answer(parameters));
        }

        return Task.FromResult(method switch
        {
            "users.info" => UserInfo(parameters.Single(pair => pair.Key == "user").Value),
            "conversations.list" => ImPage(parameters),
            "conversations.replies" => Replies(parameters),
            _ => throw new InvalidOperationException("Unexpected call " + method),
        });
    }

    public Task<GetTokenResult> WriteAsync(string agentName, string reason, string method, string formJson)
    {
        var form = JsonSerializer.Deserialize<Dictionary<string, string>>(formJson)!;
        Writes.Add((agentName, reason, method, form));

        if (WriteResult.ExitCode == 0)
        {
            Messages.Add((form["channel"], NewTs, StoredAuthor, form["text"]));
        }

        return Task.FromResult(WriteResult);
    }

    private GetTokenResult UserInfo(string id) =>
        Users.TryGetValue(id, out var user)
            ? Ok(JsonSerializer.Serialize(new { ok = true, user }))
            : Ok("""{"ok":false,"error":"user_not_found"}""");

    private GetTokenResult ImPage(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var cursor = parameters.FirstOrDefault(pair => pair.Key == "cursor").Value;
        var index = cursor is null ? 0 : int.Parse(cursor);
        var next = index + 1 < ImPages.Count ? (index + 1).ToString() : "";

        return Ok(JsonSerializer.Serialize(new { ok = true, channels = ImPages[index], response_metadata = new { next_cursor = next } }));
    }

    private GetTokenResult Replies(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var channel = parameters.Single(pair => pair.Key == "channel").Value;
        var wanted = parameters.Single(pair => pair.Key == "oldest").Value;
        var found = Messages.Where(message => message.Channel == channel && message.Ts == wanted)
            .Select(message => new Dictionary<string, string> { ["ts"] = message.Ts, ["user"] = message.User, ["text"] = message.Text });

        return Ok(JsonSerializer.Serialize(new { ok = true, messages = found }));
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
    [Theory]
    [InlineData("**bold** and *italic*", "*bold* and _italic_")]
    [InlineData("[the PR](https://github.com/x/y/pull/1)", "<https://github.com/x/y/pull/1|the PR>")]
    [InlineData("Tom & Jerry <@U123>", "Tom &amp; Jerry &lt;@U123&gt;")]
    [InlineData("- one\n- two", "• one\n• two")]
    public void Markdown_is_converted_to_mrkdwn_and_signed(string markdown, string expected)
    {
        var signed = SlackSignedText.FromMarkdown(markdown, Signing.Model);

        signed.Text.Should().Be(expected + "\n\n" + Signing.SignedAs);
        signed.Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Hi Mark.\n\n- Gavin, via claude-opus-5-5\n")]
    [InlineData("Hi Mark.\n\n-- Gavin, via claude-opus-5-5")]
    public void A_body_already_signed_is_not_signed_twice_and_the_signature_is_not_a_bullet(string markdown)
    {
        var text = SlackSignedText.FromMarkdown(markdown, Signing.Model).Text;

        text.Should().EndWith("Gavin, via claude-opus-5-5");
        text.Split("Gavin, via ").Should().HaveCount(2);
        text.Should().NotContain(SlackMrkdwn.Bullet);
    }

    [Fact]
    public void A_body_signed_with_another_model_is_kept_as_written_and_warned()
    {
        var signed = SlackSignedText.FromMarkdown("Hi Mark.\n\n- Gavin, via gpt-6\n", Signing.Model);

        signed.Text.Should().Be("Hi Mark.\n\n- Gavin, via gpt-6");
        signed.Warnings.Should().ContainSingle().Which.Should().Contain("gpt-6");
    }

    [Fact]
    public void The_help_documents_every_argument()
    {
        new SendSlackDmPlugin(new FakeGetToken(), TextWriter.Null, TextWriter.Null).HelpText
            .Should().Contain("to=<slack user id>").And.Contain("model=<model>").And.Contain("--grant=").And.Contain("--dry-run");
    }
}

public sealed class RunTests : IDisposable
{
    private const string Grant = "11111111-2222-3333-4444-555555555555";
    private const string MarkDescribed = "Mark Smith (@mark.smith, U0MARK)";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "slack-dm-tests-" + Guid.NewGuid().ToString("N"));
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

    private Task<int> Run(params string[] args) => RunWithoutDefaultModel([Signing.ModelArg, .. args]);

    private Task<int> RunWithoutDefaultModel(params string[] args) => new SendSlackDmPlugin(_getToken, _out, _err).RunAsync(args);

    [Fact]
    public async Task A_message_goes_to_the_open_direct_message_signed_and_is_confirmed_by_reading_it_back()
    {
        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi Mark, **thanks**.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitConfirmed, _err.ToString());
        var write = _getToken.Writes.Should().ContainSingle().Subject;
        write.Method.Should().Be("chat.postMessage");
        write.Form.Should().Equal(new Dictionary<string, string>
        {
            ["channel"] = FakeGetToken.MarkDm,
            ["text"] = "Hi Mark, *thanks*.\n\n" + Signing.SignedAs,
        });
        write.Agent.Should().Be(SendSlackDmPlugin.DefaultAgentName);
        write.Reason.Should().Contain(MarkDescribed);
        _getToken.Calls.Select(call => call.Method).Should().Equal("auth.test", "users.info", "conversations.list", "conversations.replies", "chat.getPermalink");
        _getToken.Calls.Should().OnlyContain(call => call.Grant == Grant);
        _getToken.Calls[1].Parameters.Should().Contain(new KeyValuePair<string, string>("user", FakeGetToken.Mark));
        _getToken.Calls[2].Parameters.Should().Contain(new KeyValuePair<string, string>("types", "im"));
        _out.ToString().Should().Contain(MarkDescribed).And.Contain(FakeGetToken.Permalink).And.Contain("Done:");
    }

    [Fact]
    public async Task A_direct_message_on_a_later_page_is_found_by_following_the_cursor()
    {
        _getToken.ImPages.Insert(0, [new { id = "D0FIRST", user = "U0FIRST" }]);

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitConfirmed, _err.ToString());
        _getToken.Calls.Where(call => call.Method == "conversations.list").Should().HaveCount(2);
        _getToken.Calls.Where(call => call.Method == "conversations.list").Last().Parameters
            .Should().Contain(new KeyValuePair<string, string>("cursor", "1"));
        _getToken.Writes.Single().Form["channel"].Should().Be(FakeGetToken.MarkDm);
    }

    [Fact]
    public async Task A_dry_run_names_the_person_and_prints_the_exact_signed_text_with_no_write()
    {
        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi Mark, **thanks**.")}", $"--grant={Grant}", "--dry-run");

        code.Should().Be(SendSlackDmPlugin.ExitConfirmed, _err.ToString());
        _getToken.Writes.Should().BeEmpty();
        _getToken.Calls.Select(call => call.Method).Should().Equal("auth.test", "users.info", "conversations.list");
        _out.ToString().Should().Contain(MarkDescribed)
            .And.Contain(FakeGetToken.MarkDm)
            .And.Contain("Hi Mark, *thanks*.\n\n" + Signing.SignedAs)
            .And.Contain("Dry run: nothing was sent.");
    }

    [Fact]
    public async Task An_unknown_user_id_is_refused_with_nothing_sent()
    {
        var code = await Run("to=U0NOBODY", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
        _getToken.Calls.Select(call => call.Method).Should().Equal("auth.test", "users.info");
        _err.ToString().Should().Contain("U0NOBODY").And.Contain("user_not_found");
    }

    [Fact]
    public async Task An_unknown_user_id_is_refused_on_a_dry_run_too()
    {
        var code = await Run("to=U0NOBODY", $"body={Body("Hi.")}", $"--grant={Grant}", "--dry-run");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
        _out.ToString().Should().NotContain("Dry run");
    }

    [Theory]
    [InlineData(true, false, "deactivated")]
    [InlineData(false, true, "bot")]
    public async Task A_deactivated_account_or_a_bot_is_refused_with_nothing_sent(bool deleted, bool isBot, string reason)
    {
        _getToken.Users["U0ODD"] = new { id = "U0ODD", name = "odd", real_name = "Odd One", deleted, is_bot = isBot };

        var code = await Run("to=U0ODD", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
        _getToken.Calls.Select(call => call.Method).Should().NotContain("conversations.list");
        _err.ToString().Should().Contain(reason).And.Contain("Odd One");
    }

    [Fact]
    public async Task No_open_direct_message_is_refused_naming_conversations_open()
    {
        _getToken.ImPages.Clear();
        _getToken.ImPages.Add([new { id = "D0OTHER", user = "U0OTHER" }]);

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
        _err.ToString().Should().Contain(MarkDescribed).And.Contain("conversations.open");
    }

    [Fact]
    public async Task A_failed_read_of_who_you_are_is_refused_with_nothing_sent()
    {
        _getToken.Answers["auth.test"] = _ => new GetTokenResult(3, "", "grant expired");

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().BeEmpty();
        _err.ToString().Should().Contain("grant expired");
    }

    [Fact]
    public async Task A_refused_approval_reports_nothing_sent()
    {
        _getToken.WriteResult = new GetTokenResult(3, "", "approval denied");

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Writes.Should().ContainSingle();
        _getToken.Calls.Select(call => call.Method).Should().NotContain("conversations.replies");
        _err.ToString().Should().Contain("approval denied");
    }

    public static TheoryData<string, string[]> RefusedArguments => new()
    {
        { "no recipient", ["body={body}", $"--grant={Grant}"] },
        { "no body", [$"to={FakeGetToken.Mark}", $"--grant={Grant}"] },
        { "no grant", [$"to={FakeGetToken.Mark}", "body={body}"] },
        { "no grant on a dry run", [$"to={FakeGetToken.Mark}", "body={body}", "--dry-run"] },
        { "a name, not an id", ["to=mark.smith", "body={body}", $"--grant={Grant}"] },
        { "a channel id", ["to=C0123ABCD", "body={body}", $"--grant={Grant}"] },
        { "a mention", ["to=<@U0MARK>", "body={body}", $"--grant={Grant}"] },
        { "unknown argument", [$"to={FakeGetToken.Mark}", "body={body}", $"--grant={Grant}", "--update"] },
        { "missing body file", [$"to={FakeGetToken.Mark}", "body=C:/definitely/not/here.md", $"--grant={Grant}"] },
        { "empty agent", [$"to={FakeGetToken.Mark}", "body={body}", $"--grant={Grant}", "agent="] },
    };

    [Theory]
    [MemberData(nameof(RefusedArguments))]
    public async Task Bad_arguments_are_refused_with_zero_calls(string because, string[] template)
    {
        var body = Body("Hi.");
        var code = await Run(template.Select(arg => arg.Replace("{body}", body)).ToArray());

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent, because);
        _getToken.Calls.Should().BeEmpty(because);
        _getToken.Writes.Should().BeEmpty(because);
        _err.ToString().Should().NotBeNullOrWhiteSpace(because);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("model=", false)]
    [InlineData("model=   ", false)]
    [InlineData("model=claude\u2014opus", false)]
    [InlineData("model=123456789012345678901", false)]
    [InlineData(null, true)]
    [InlineData("model=claude\u2014opus", true)]
    public async Task A_missing_or_invalid_model_is_refused_with_zero_calls(string? modelArg, bool dryRun)
    {
        var args = new List<string> { $"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}" };
        if (modelArg is not null)
        {
            args.Add(modelArg);
        }

        if (dryRun)
        {
            args.Add("--dry-run");
        }

        var code = await RunWithoutDefaultModel(args.ToArray());

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
        _err.ToString().Should().Contain("model=");
    }

    [Theory]
    [InlineData("   \n")]
    [InlineData("Hi \u2014 Mark.")]
    [InlineData("Hi @copilot, look at this.")]
    public async Task An_empty_body_an_em_dash_or_a_blocked_mention_is_refused_with_zero_calls(string markdown)
    {
        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body(markdown)}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitNothingSent);
        _getToken.Calls.Should().BeEmpty();
        _getToken.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_post_that_lands_in_another_channel_is_reported_as_unconfirmed()
    {
        _getToken.WriteResult = FakeGetToken.Ok($$"""{"ok":true,"channel":"D0ELSEWHERE","ts":"{{FakeGetToken.NewTs}}"}""");

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitSentButUnconfirmed);
        _err.ToString().Should().Contain("D0ELSEWHERE").And.Contain("retry may send twice");
    }

    [Fact]
    public async Task A_message_that_does_not_read_back_is_reported_as_unconfirmed()
    {
        _getToken.Answers["conversations.replies"] = _ => FakeGetToken.Ok("""{"ok":true,"messages":[]}""");

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitSentButUnconfirmed);
        _out.ToString().Should().NotContain("Done:");
    }

    [Fact]
    public async Task A_message_that_reads_back_as_someone_else_is_reported_as_unconfirmed()
    {
        _getToken.StoredAuthor = "U0SOMEONE";

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitSentButUnconfirmed);
        _err.ToString().Should().Contain("U0SOMEONE");
    }

    [Fact]
    public async Task A_permalink_that_cannot_be_read_is_a_warning_on_a_confirmed_send()
    {
        _getToken.Answers["chat.getPermalink"] = _ => FakeGetToken.Ok("""{"ok":false,"error":"missing_scope"}""");

        var code = await Run($"to={FakeGetToken.Mark}", $"body={Body("Hi.")}", $"--grant={Grant}");

        code.Should().Be(SendSlackDmPlugin.ExitConfirmed, _err.ToString());
        _err.ToString().Should().Contain("permalink").And.Contain("missing_scope");
        _out.ToString().Should().Contain("Done:");
    }
}
