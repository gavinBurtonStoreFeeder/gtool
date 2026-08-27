using Gavin.Sdk;

namespace Gavin.Plugins.GitHubReply;

public sealed class GitHubReplyPlugin : IGavinPlugin
{
    public string Command => "github-reply";
    public string Description => "Reply to a GitHub entity, picking the right mechanism from the url you paste";

    public string HelpText => """
        Usage:
          gavin github-reply url=<github-url> body=<file.md>
          gavin github-reply url=<github-url> body=<file.md> --quote=enable
          gavin github-reply url=<github-url> body=<file.md> --dry-run

        url            The browser url of the thing you are replying to, fragment included. The
                       fragment is what says which kind of entity it is, so keep it.
        body           Path to a markdown file holding the reply. Sent as markdown, not converted:
                       GitHub renders it itself. Do not sign it, the plugin appends
                       "- Gavin, via Claude Code" itself and will not double it up if you already did.
        --quote=enable Prefix the reply with a short quote of the original and an @mention. Default
                       is disable. Ignored where the url names a conversation rather than something
                       somebody said, and where the reply is already threaded under the original.
        --dry-run      Print the exact body that would be posted, and post nothing.

        No repo= or pr= argument: the url already carries the owner, repo and ids, and asking twice
        only invites a mismatch.

        What each url shape means:

          /pull/<n>#discussion_r<id>          inline review comment, replied to inside its thread
          /pull/<n>#issuecomment-<id>         top level PR comment, answered with a new comment
          /pull/<n>#pullrequestreview-<id>    a submitted review, answered with a new comment
          /pull/<n>                           the pull request conversation
          /issues/<n>#issuecomment-<id>       issue comment, answered with a new comment
          /issues/<n>                         the issue conversation
          /commit/<sha>#commitcomment-<id>    commit comment

        Only #discussion_r and #commitcomment- have a real reply endpoint. For the rest GitHub has
        no threading at all, so the best available is a new comment, which is why --quote=enable
        exists.

        Examples:
          gavin github-reply url=https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3861838428 body=C:/tmp/reply.md
          gavin github-reply url=https://github.com/StoreFeeder/sfclassic/pull/8998#issuecomment-5413098380 body=C:/tmp/reply.md --quote=enable
        """;

    private readonly IGitHubRunner _gh;

    public GitHubReplyPlugin() : this(new GhCliRunner())
    {
    }

    public GitHubReplyPlugin(IGitHubRunner gh)
    {
        _gh = gh;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? url = null, bodyPath = null;
        var dryRun = false;
        var quote = false;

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
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.StartsWith("--quote=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg[8..];
                if (value.Equals("enable", StringComparison.OrdinalIgnoreCase))
                {
                    quote = true;
                }
                else if (value.Equals("disable", StringComparison.OrdinalIgnoreCase))
                {
                    quote = false;
                }
                else
                {
                    return Fail($"--quote takes enable or disable, got '{value}'.");
                }
            }
            else
            {
                return Fail($"Unrecognised argument '{arg}'.");
            }
        }

        if (url is null || bodyPath is null)
        {
            return Fail("Missing required argument. Need: url=<github-url> body=<file.md>");
        }

        if (!File.Exists(bodyPath))
        {
            return Fail($"Body file not found: {bodyPath}");
        }

        var body = await File.ReadAllTextAsync(bodyPath);
        if (string.IsNullOrWhiteSpace(body))
        {
            return Fail($"Body file is empty: {bodyPath}");
        }

        var parse = ReplyTargetFactory.Parse(url);
        if (!parse.IsRecognised)
        {
            return Fail(parse.Message);
        }

        var target = parse.Target!;
        Console.WriteLine($"Replying to {target.Describe()}");
        Console.WriteLine(target.IsThreaded
            ? "  threaded: the reply lands inside the original thread"
            : "  not threaded: GitHub has no reply endpoint here, so this posts a new comment");

        if (quote)
        {
            if (target.IsThreaded)
            {
                Console.WriteLine("  quote ignored: the thread already shows what you are answering");
            }
            else if (target.QuoteSourcePath is null)
            {
                Console.WriteLine("  quote ignored: a conversation url names no single comment to quote");
            }
            else
            {
                body = await target.BuildQuotedBodyAsync(_gh, body);
            }
        }

        // Signed last, so the signature sits at the bottom rather than above a quote block.
        body = Signature.Apply(body);

        if (dryRun)
        {
            Console.WriteLine("  body that would be posted:");
            Console.WriteLine();
            Console.WriteLine(body.TrimEnd());
            Console.WriteLine();
        }

        var outcome = await target.PostAsync(_gh, body, dryRun);

        if (!outcome.IsSuccess)
        {
            Console.Error.WriteLine($"FAIL: {outcome.Message}");
            return 1;
        }

        if (outcome.Url is not null)
        {
            Console.WriteLine(outcome.Url);
        }

        Console.WriteLine($"Done: {outcome.Message}");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
