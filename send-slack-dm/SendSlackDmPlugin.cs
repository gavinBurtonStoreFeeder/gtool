using System.Text.RegularExpressions;
using Gavin.Lib.Slack;
using Gavin.Sdk;

namespace Gavin.Plugins.SendSlackDm;

public sealed record SlackDmArguments(string Recipient, string BodyPath, ModelName Model, string AgentName, string Grant, bool DryRun);

public sealed record SlackDmArgumentParse(SlackDmArguments? Arguments, string Error)
{
    public bool IsValid => Arguments is not null;

    public static SlackDmArgumentParse Rejected(string error) => new(null, error);
}

public sealed partial class SendSlackDmPlugin : IGavinPlugin
{
    public const string DefaultAgentName = "gavin send-slack-dm";

    public const int ExitConfirmed = 0;

    public const int ExitNothingSent = 1;

    public const int ExitSentButUnconfirmed = 2;

    public string Command => "send-slack-dm";

    public string Description => "Send a Slack direct message as Gavin to one person, named by their Slack user id, from a markdown file";

    public string HelpText => """
        Usage:
          gavin send-slack-dm to=<slack user id> body=<file.md> model=<model> --grant=<guid>
          gavin send-slack-dm to=<slack user id> body=<file.md> model=<model> --grant=<guid> --dry-run

        to         The recipient's Slack user id, e.g. U0123ABCD (from their profile, "Copy member
                   ID"). Names are not looked up. The id is read with users.info before anything is
                   sent, so the output and the approval window name the real person. An id that does
                   not resolve, or names a deactivated account or a bot, is refused with nothing sent.
        body       Path to a markdown file holding the message. It is converted to Slack mrkdwn by
                   SlackMrkdwn, exactly as upsert-slack-reply does: **bold** becomes *bold*, *italic*
                   becomes _italic_, [label](url) becomes <url|label>, - items become bullets, and
                   &, < and > are escaped, so no mention (<@U...>, <!here>) can be written. Do not
                   sign it: "- Gavin, via <model>" is appended, and not doubled if the last non-empty
                   line is already "- Gavin, via <anything>". A body signed with a different model is
                   sent as written, with a warning.
        model      Required, --dry-run included. The name of the model you are running as, e.g.
                   claude-opus-5-5. It goes into the sign-off. Letters, digits, '.', '-', '_', '/',
                   ':' and spaces, at most 20 characters. Missing or invalid is refused before any
                   call.
        --grant=   The get-token read grant for the slack adapter, from
                   get-token grant slack <agent-name> "<reason>". Required, --dry-run included,
                   because even a dry run reads who the id names. It reads who you are (auth.test),
                   the recipient (users.info), your open direct messages (conversations.list) and,
                   after the send, the message itself (conversations.replies, chat.getPermalink).
        --dry-run  Do every read, print the person, the direct message channel and the exact signed
                   text, and stop. Nothing is written.
        agent=     The name shown in the get-token approval window. Default
                   SendSlackDmPlugin.DefaultAgentName.

        The message goes to the direct message you already have open with that person, found with
        conversations.list. If you have none, the run is refused with nothing sent: opening one
        needs conversations.open, which the get-token slack adapter does not allow, so start the
        conversation in Slack first. The token needs im:read and im:history for these reads, and
        users:read for users.info.

        The write itself goes through get-token write, never the grant: get-token opens its own
        approval window for the post, naming the person and showing the whole text, and asks for
        Windows Hello. A read grant cannot post. The token needs the chat:write user scope.

        Before the write: the text is refused if it holds an em dash (EmDashGuard) or a blocked bot
        mention (MentionGuard), checked over exactly the text that would be sent, and those checks
        make no call at all. Then the reads above; any failure among them is a refusal. Every
        refusal makes no write.

        After the write: the message is read back from the direct message with
        conversations.replies. It is confirmed when Slack placed it in that direct message and it
        reads back as yours; a stored text that differs from what was sent is reported as a
        warning. Slack's "ok" alone is never taken as proof.

        Output: who the message is for, the channel and text, then the permalink of the confirmed
        message.

        Exit codes:
          0  sent and confirmed by reading it back, or a dry run
          1  nothing was sent: bad arguments, a guard, an unknown or unusable user id, no open
             direct message, a failed read, approval refused, or Slack refused the write
          2  the message was sent but reading it back did not confirm it. Check the direct
             message before retrying, or a retry may send twice.

        Examples:
          gavin send-slack-dm to=U0123ABCD body=C:/tmp/dm.md model=claude-opus-5-5 --grant=<guid> --dry-run
          gavin send-slack-dm to=U0123ABCD body=C:/tmp/dm.md model=claude-opus-5-5 --grant=<guid>
        """;

    private readonly SlackApi _slack;
    private readonly TextWriter _out;
    private readonly TextWriter _error;

    public SendSlackDmPlugin() : this(new GetTokenCliRunner(), Console.Out, Console.Error)
    {
    }

    public SendSlackDmPlugin(IGetTokenRunner getToken, TextWriter output, TextWriter error)
    {
        _slack = new SlackApi(getToken);
        _out = output;
        _error = error;
    }

    [GeneratedRegex("^[UW][A-Z0-9]{2,}$")]
    private static partial Regex SlackUserIdShape();

    public static SlackDmArgumentParse ParseArguments(string[] args)
    {
        string? recipient = null, bodyPath = null, grant = null, modelArg = null;
        var agentName = DefaultAgentName;
        var dryRun = false;

        foreach (var arg in args)
        {
            if (arg.StartsWith("to=", StringComparison.OrdinalIgnoreCase))
            {
                recipient = arg[3..].Trim();
            }
            else if (arg.StartsWith("body=", StringComparison.OrdinalIgnoreCase))
            {
                bodyPath = arg[5..];
            }
            else if (arg.StartsWith(ModelName.ArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                modelArg = arg[ModelName.ArgumentPrefix.Length..];
            }
            else if (arg.StartsWith("agent=", StringComparison.OrdinalIgnoreCase))
            {
                agentName = arg[6..];
            }
            else if (arg.StartsWith("--grant=", StringComparison.OrdinalIgnoreCase))
            {
                grant = arg[8..];
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return SlackDmArgumentParse.Rejected($"Unrecognised argument '{arg}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(recipient) || string.IsNullOrWhiteSpace(bodyPath))
        {
            return SlackDmArgumentParse.Rejected("Missing required argument. Need: to=<slack user id> body=<file.md> model=<model> --grant=<guid>");
        }

        if (!SlackUserIdShape().IsMatch(recipient))
        {
            return SlackDmArgumentParse.Rejected($"to={recipient} is not a Slack user id. Pass the member id, such as U0123ABCD, from the person's Slack profile; names are not looked up.");
        }

        var model = ModelName.Parse(modelArg);
        if (!model.IsValid)
        {
            return SlackDmArgumentParse.Rejected(model.Refusal);
        }

        if (string.IsNullOrWhiteSpace(agentName))
        {
            return SlackDmArgumentParse.Rejected("agent= needs a name.");
        }

        if (string.IsNullOrWhiteSpace(grant))
        {
            return SlackDmArgumentParse.Rejected("--grant=<guid> is required, --dry-run included, to read who the user id names and to read the message back. Get one with: get-token grant slack <agent-name> \"<reason>\".");
        }

        return new SlackDmArgumentParse(new SlackDmArguments(recipient, bodyPath, model.Model!, agentName, grant, dryRun), "");
    }

    public async Task<int> RunAsync(string[] args)
    {
        var parse = ParseArguments(args);

        if (!parse.IsValid)
        {
            return Refuse(parse.Error);
        }

        var arguments = parse.Arguments!;

        if (!File.Exists(arguments.BodyPath))
        {
            return Refuse($"Body file not found: {arguments.BodyPath}");
        }

        var markdown = await File.ReadAllTextAsync(arguments.BodyPath);

        if (string.IsNullOrWhiteSpace(markdown))
        {
            return Refuse($"Body file is empty: {arguments.BodyPath}");
        }

        var signed = SlackSignedText.FromMarkdown(markdown, arguments.Model);
        foreach (var warning in signed.Warnings)
        {
            _error.WriteLine(warning);
        }

        var text = signed.Text;

        if (EmDashGuard.Contains(text))
        {
            return Refuse($"BLOCKED: the message from {arguments.BodyPath} contains an em dash. Replace it and retry.");
        }

        var (mentionBlocked, mentions) = MentionGuard.Check(text);

        if (mentionBlocked)
        {
            return Refuse($"BLOCKED: the message from {arguments.BodyPath} mentions {string.Join(", ", mentions)}, which would call a bot. Remove the mention and retry.");
        }

        var grant = arguments.Grant;
        var self = await _slack.OwnUserIdAsync(grant);

        if (!self.IsFound)
        {
            return Refuse($"Could not read who you are, so nothing was sent: {self.Error}");
        }

        var lookup = await _slack.UserAsync(grant, arguments.Recipient);

        if (!lookup.IsFound)
        {
            return Refuse($"User id {arguments.Recipient} did not resolve to a person, so nothing was sent: {lookup.Error}");
        }

        var recipient = lookup.Value!;

        if (recipient.IsDeleted)
        {
            return Refuse($"{recipient.Described} is a deactivated account, so nothing was sent.");
        }

        if (recipient.IsBot)
        {
            return Refuse($"{recipient.Described} is a bot, not a person, so nothing was sent.");
        }

        var channel = await _slack.DirectMessageChannelAsync(grant, recipient.Id);

        if (!channel.IsFound)
        {
            return Refuse($"No direct message with {recipient.Described} to send in, so nothing was sent: {channel.Error}");
        }

        var dm = channel.Value!;

        _out.WriteLine($"Sending a direct message to {recipient.Described}");
        _out.WriteLine($"  channel: {dm}");
        _out.WriteLine($"  method: {SlackApi.PostMethod}");

        if (arguments.DryRun)
        {
            _out.WriteLine("  text that would be sent:");
            _out.WriteLine();
            _out.WriteLine(text);
            _out.WriteLine();
            _out.WriteLine("Dry run: nothing was sent.");
            return ExitConfirmed;
        }

        var written = await _slack.WriteAsync(
            arguments.AgentName,
            $"Direct message to {recipient.Described}",
            SlackApi.PostMethod,
            [new("channel", dm), new("text", text)]);

        if (!written.IsFound)
        {
            return Refuse($"Not sent: {written.Error}");
        }

        var ts = written.Value!.Ts;

        if (written.Value.Channel != dm)
        {
            return Unconfirmed($"Slack answered ok with ts {ts}, but in channel {written.Value.Channel}, not the direct message {dm} with {recipient.Described}.");
        }

        var readBack = await _slack.FindMessageAsync(grant, dm, ts, ts);

        if (!readBack.IsFound)
        {
            return Unconfirmed($"Slack answered ok with ts {ts}, but reading it back failed: {readBack.Error}");
        }

        var message = readBack.Value!;

        if (message.User != self.Value)
        {
            return Unconfirmed($"Message {ts} was read back from user {message.User ?? "unknown"}, expected you ({self.Value}).");
        }

        if (!SlackSignedText.SameText(message.Text, text))
        {
            _out.WriteLine("Warning: the stored text differs from what was sent. Stored:");
            _out.WriteLine(message.Text);
        }

        var permalink = await _slack.PermalinkAsync(grant, dm, ts);

        if (permalink.IsFound)
        {
            _out.WriteLine(permalink.Value);
        }
        else
        {
            _error.WriteLine($"Warning: the message is confirmed, but its permalink could not be read: {permalink.Error}");
        }

        _out.WriteLine($"Done: sent to {recipient.Described} and read back as message {ts} in {dm}.");
        return ExitConfirmed;
    }

    private int Refuse(string message)
    {
        _error.WriteLine(message);
        return ExitNothingSent;
    }

    private int Unconfirmed(string message)
    {
        _error.WriteLine($"Warning: {message}");
        _error.WriteLine("Check the direct message before retrying, or a retry may send twice.");
        return ExitSentButUnconfirmed;
    }
}
