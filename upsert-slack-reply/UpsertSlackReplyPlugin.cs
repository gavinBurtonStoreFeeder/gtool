using Gavin.Sdk;

namespace Gavin.Plugins.UpsertSlackReply;

public sealed record SlackReplyArguments(string Url, string BodyPath, ModelName Model, string AgentName, string? Grant, bool Update, bool DryRun);

public sealed record SlackReplyArgumentParse(SlackReplyArguments? Arguments, string Error)
{
    public bool IsValid => Arguments is not null;

    public static SlackReplyArgumentParse Rejected(string error) => new(null, error);
}

public sealed class UpsertSlackReplyPlugin : IGavinPlugin
{
    public const string DefaultAgentName = "gavin upsert-slack-reply";

    public const int ExitConfirmed = 0;

    public const int ExitNothingSent = 1;

    public const int ExitSentButUnconfirmed = 2;

    public string Command => "upsert-slack-reply";

    public string Description => "Reply in a Slack thread as Gavin, or correct one of his replies, from a markdown file and a permalink";

    public string HelpText => """
        Usage:
          gavin upsert-slack-reply url=<slack permalink> body=<file.md> model=<model> --grant=<guid>
          gavin upsert-slack-reply url=<slack permalink> body=<file.md> model=<model> --grant=<guid> --update
          gavin upsert-slack-reply url=<slack permalink> body=<file.md> model=<model> --dry-run

        url        The Slack permalink of the message you are answering, as copied from Slack.
                   https://<workspace>.slack.com/archives/<channel>/p<digits> names a message,
                   and the reply goes into that message's thread. A link to a reply inside a
                   thread carries ?thread_ts=<ts>&cid=<channel>, and the reply goes into that
                   thread. Keep the query string: without it a threaded reply's link names no
                   thread. There is no channel= argument, because the url already names it.
        body       Path to a markdown file holding the reply. It is converted to Slack mrkdwn
                   here (SlackMrkdwn): **bold** and __bold__ become *bold*, *italic* becomes
                   _italic_, ~~struck~~ becomes ~struck~, [label](url) becomes <url|label>,
                   a heading becomes a bold line, - items become SlackMrkdwn.Bullet items,
                   numbered items keep their numbers, > quotes and code stay. A single line
                   break inside a paragraph is a space, as in any markdown; a blank line starts
                   a new paragraph. &, < and > are escaped, so nothing is escaped by hand, and
                   no mention can be written: <@U...>, <!here> and <!channel> post as text.
                   Do not sign it: "- Gavin, via <model>" is appended, and not doubled if the
                   last non-empty line is already "- Gavin, via <anything>". A body signed with
                   a different model is sent as written, with a warning.
        model      Required, --dry-run included. The name of the model you are running as, e.g.
                   claude-opus-5-5. It goes into the sign-off. Letters, digits, '.', '-', '_',
                   '/', ':' and spaces, at most 20 characters. Missing or invalid is refused
                   before any call.
        --grant=   The get-token grant for the slack adapter, from
                   get-token grant slack <agent-name> "<reason>". It is a read grant: it reads
                   who you are (auth.test) and the thread (conversations.replies), before the
                   write and again to confirm it. Required unless --dry-run.
        --update   Replace the message the url names instead of answering it (chat.update), for
                   correcting a reply. The url must name one of Gavin's own messages: anyone
                   else's is refused before anything is sent. A message that already holds the
                   exact text is left alone.
        --dry-run  Print the channel, the thread, the method and the exact signed text, and stop.
                   Makes no call at all, not even a read, so it needs no grant.
        agent=     The name shown in the get-token approval window. Default
                   UpsertSlackReplyPlugin.DefaultAgentName.

        The write itself goes through get-token write, never the grant: get-token opens its own
        approval window for every post or update, naming the channel and showing the whole
        text, and asks for Windows Hello. A read grant cannot post. The Slack token needs the
        chat:write user scope for this.

        Before the write: the text is refused if it holds an em dash (EmDashGuard) or a blocked
        bot mention (MentionGuard), checked over exactly the text that would be posted; the
        grant reads who you are; a reply checks the thread exists, and --update checks the
        message exists and is yours. Every refusal makes no write.

        After the write: the message is read back with conversations.replies. A reply is
        confirmed when the new message is in the expected thread and is yours, and a stored
        text that differs from what was sent is reported as a warning. An update is confirmed
        only when the stored text equals what was sent. Slack's "ok" alone is never taken as
        proof.

        Output: what is being done, then the permalink of the confirmed message.

        Exit codes:
          0  done and confirmed by reading it back, or a dry run, or nothing to change
          1  nothing was sent: bad arguments, a guard, a failed read, approval refused,
             or Slack refused the write
          2  the write was sent but reading it back did not confirm it. Check the thread
             before retrying, or a retry may post twice.

        Examples:
          gavin upsert-slack-reply url=https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269 body=C:/tmp/reply.md model=claude-opus-5-5 --dry-run
          gavin upsert-slack-reply url=https://storefeeder.slack.com/archives/C0123ABCD/p1789642121073269 body=C:/tmp/reply.md model=claude-opus-5-5 --grant=<guid>
          gavin upsert-slack-reply "url=https://storefeeder.slack.com/archives/C0123ABCD/p1789642200000100?thread_ts=1789642121.073269&cid=C0123ABCD" body=C:/tmp/fix.md model=claude-opus-5-5 --grant=<guid> --update
        """;

    private readonly SlackApi _slack;
    private readonly TextWriter _out;
    private readonly TextWriter _error;

    public UpsertSlackReplyPlugin() : this(new GetTokenCliRunner(), Console.Out, Console.Error)
    {
    }

    public UpsertSlackReplyPlugin(IGetTokenRunner getToken, TextWriter output, TextWriter error)
    {
        _slack = new SlackApi(getToken);
        _out = output;
        _error = error;
    }

    public static SlackReplyArgumentParse ParseArguments(string[] args)
    {
        string? url = null, bodyPath = null, grant = null, modelArg = null;
        var agentName = DefaultAgentName;
        var update = false;
        var dryRun = false;

        foreach (var arg in args)
        {
            if (arg.StartsWith("url=", StringComparison.OrdinalIgnoreCase))
            {
                url = arg[4..];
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
            else if (arg.Equals("--update", StringComparison.OrdinalIgnoreCase))
            {
                update = true;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return SlackReplyArgumentParse.Rejected($"Unrecognised argument '{arg}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(bodyPath))
        {
            return SlackReplyArgumentParse.Rejected("Missing required argument. Need: url=<slack permalink> body=<file.md> model=<model>");
        }

        var model = ModelName.Parse(modelArg);
        if (!model.IsValid)
        {
            return SlackReplyArgumentParse.Rejected(model.Refusal);
        }

        if (string.IsNullOrWhiteSpace(agentName))
        {
            return SlackReplyArgumentParse.Rejected("agent= needs a name.");
        }

        if (!dryRun && string.IsNullOrWhiteSpace(grant))
        {
            return SlackReplyArgumentParse.Rejected("--grant=<guid> is required to check the thread and read the post back. Get one with: get-token grant slack <agent-name> \"<reason>\". Or use --dry-run.");
        }

        return new SlackReplyArgumentParse(new SlackReplyArguments(url, bodyPath, model.Model!, agentName, grant, update, dryRun), "");
    }

    public static SignedBody BuildText(string markdown, ModelName model)
    {
        var lines = SlackMrkdwn.FromMarkdown(markdown).Split('\n').ToList();
        var last = lines.FindLastIndex(line => line.Trim().Length > 0);

        if (last >= 0)
        {
            var trimmed = lines[last].Trim();
            var unbulleted = trimmed.StartsWith(SlackMrkdwn.Bullet, StringComparison.Ordinal)
                ? trimmed[SlackMrkdwn.Bullet.Length..].Trim()
                : "";

            if (Signature.IsSignatureLine(unbulleted))
            {
                lines[last] = "- " + unbulleted;
            }
        }

        var signed = Signature.Apply(string.Join("\n", lines), model);
        return signed with { Text = signed.Text.TrimEnd() };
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

        var linkParse = SlackPermalinkParser.Parse(arguments.Url);

        if (!linkParse.IsRecognised)
        {
            return Refuse(linkParse.Message);
        }

        var link = linkParse.Link!;
        var signed = BuildText(markdown, arguments.Model);
        foreach (var warning in signed.Warnings)
        {
            _error.WriteLine(warning);
        }

        var text = signed.Text;

        if (EmDashGuard.Contains(text))
        {
            return Refuse($"BLOCKED: the reply from {arguments.BodyPath} contains an em dash. Replace it and retry.");
        }

        var (mentionBlocked, mentions) = MentionGuard.Check(text);

        if (mentionBlocked)
        {
            return Refuse($"BLOCKED: the reply from {arguments.BodyPath} mentions {string.Join(", ", mentions)}, which would call a bot. Remove the mention and retry.");
        }

        var method = arguments.Update ? SlackApi.UpdateMethod : SlackApi.PostMethod;
        var threadTs = arguments.Update ? link.ThreadTs ?? link.MessageTs : link.ReplyThreadTs;

        _out.WriteLine(arguments.Update
            ? $"Replacing message {link.MessageTs} in channel {link.Channel}"
            : $"Replying in channel {link.Channel}, thread {threadTs}");
        _out.WriteLine($"  method: {method}");

        if (arguments.DryRun)
        {
            _out.WriteLine("  text that would be posted:");
            _out.WriteLine();
            _out.WriteLine(text);
            _out.WriteLine();
            _out.WriteLine("Dry run: nothing was sent.");
            return ExitConfirmed;
        }

        var grant = arguments.Grant!;
        var self = await _slack.OwnUserIdAsync(grant);

        if (!self.IsFound)
        {
            return Refuse($"Could not read who you are, so nothing was sent: {self.Error}");
        }

        return arguments.Update
            ? await UpdateAsync(arguments, link, grant, self.Value!, text)
            : await ReplyAsync(arguments, link, grant, self.Value!, text);
    }

    private async Task<int> ReplyAsync(SlackReplyArguments arguments, SlackPermalink link, string grant, string self, string text)
    {
        var parent = await _slack.FindMessageAsync(grant, link.Channel, link.ReplyThreadTs, link.ReplyThreadTs);

        if (!parent.IsFound)
        {
            return Refuse($"Could not find the thread to reply in, so nothing was sent: {parent.Error}");
        }

        var written = await _slack.WriteAsync(
            arguments.AgentName,
            $"Reply in the Slack thread {arguments.Url.Trim()}",
            SlackApi.PostMethod,
            [new("channel", link.Channel), new("thread_ts", link.ReplyThreadTs), new("text", text)]);

        if (!written.IsFound)
        {
            return Refuse($"Not posted: {written.Error}");
        }

        var readBack = await _slack.FindMessageAsync(grant, link.Channel, link.ReplyThreadTs, written.Value!.Ts);

        if (!readBack.IsFound)
        {
            return Unconfirmed($"Slack answered ok with ts {written.Value.Ts}, but reading it back failed: {readBack.Error}");
        }

        var message = readBack.Value!;

        if (message.User != self || message.ThreadTs != link.ReplyThreadTs)
        {
            return Unconfirmed($"Message {message.Ts} was read back from user {message.User ?? "unknown"} in thread {message.ThreadTs ?? "none"}, expected user {self} in thread {link.ReplyThreadTs}.");
        }

        if (!SameText(message.Text, text))
        {
            _out.WriteLine("Warning: the stored text differs from what was sent. Stored:");
            _out.WriteLine(message.Text);
        }

        _out.WriteLine(link.PermalinkFor(message.Ts, link.ReplyThreadTs));
        _out.WriteLine($"Done: posted in thread {link.ReplyThreadTs} and read back as message {message.Ts}.");
        return ExitConfirmed;
    }

    private async Task<int> UpdateAsync(SlackReplyArguments arguments, SlackPermalink link, string grant, string self, string text)
    {
        var threadTs = link.ThreadTs ?? link.MessageTs;
        var existing = await _slack.FindMessageAsync(grant, link.Channel, threadTs, link.MessageTs);

        if (!existing.IsFound)
        {
            return Refuse($"Could not find the message to replace, so nothing was sent: {existing.Error}");
        }

        if (existing.Value!.User != self)
        {
            return Refuse($"Message {link.MessageTs} belongs to user {existing.Value.User ?? "unknown"}, not to you ({self}). Only your own message can be replaced, so nothing was sent.");
        }

        if (SameText(existing.Value.Text, text))
        {
            _out.WriteLine($"Nothing to change: message {link.MessageTs} already holds this text.");
            return ExitConfirmed;
        }

        var written = await _slack.WriteAsync(
            arguments.AgentName,
            $"Correct your Slack message {arguments.Url.Trim()}",
            SlackApi.UpdateMethod,
            [new("channel", link.Channel), new("ts", link.MessageTs), new("text", text)]);

        if (!written.IsFound)
        {
            return Refuse($"Not updated: {written.Error}");
        }

        var readBack = await _slack.FindMessageAsync(grant, link.Channel, threadTs, link.MessageTs);

        if (!readBack.IsFound)
        {
            return Unconfirmed($"Slack answered ok, but reading message {link.MessageTs} back failed: {readBack.Error}");
        }

        if (!SameText(readBack.Value!.Text, text))
        {
            return Unconfirmed($"Message {link.MessageTs} was read back without the new text. Stored:\n{readBack.Value.Text}");
        }

        _out.WriteLine(link.PermalinkFor(link.MessageTs, threadTs));
        _out.WriteLine($"Done: replaced message {link.MessageTs} and read the new text back.");
        return ExitConfirmed;
    }

    private static bool SameText(string stored, string sent) =>
        stored.Replace("\r\n", "\n").TrimEnd() == sent.Replace("\r\n", "\n").TrimEnd();

    private int Refuse(string message)
    {
        _error.WriteLine(message);
        return ExitNothingSent;
    }

    private int Unconfirmed(string message)
    {
        _error.WriteLine($"Warning: {message}");
        _error.WriteLine("Check the thread before retrying, or a retry may post twice.");
        return ExitSentButUnconfirmed;
    }
}
