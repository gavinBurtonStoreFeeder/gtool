using Gavin.Sdk;

namespace Gavin.Plugins.UpsertGitHubReply;

public sealed class UpsertGitHubReplyPlugin : IGavinPlugin
{
    public string Command => "upsert-github-reply";
    public string Description => "Reply to a GitHub entity, or correct a reply already posted, picking the mechanism from the url you paste";

    public string HelpText => """
        Usage:
          gavin upsert-github-reply url=<github-url> body=<file.md> model=<model>
          gavin upsert-github-reply url=<github-url> body=<file.md> model=<model> --update
          gavin upsert-github-reply url=<github-url> body=<file.md> model=<model> --quote=enable
          gavin upsert-github-reply url=<github-url> body=<file.md> model=<model> --dry-run

        url            The browser url of the thing you are answering, fragment included. The
                       fragment is what says which kind of entity it is, so keep it.
        body           Path to a markdown file holding the reply. Sent as markdown, not converted:
                       GitHub renders it itself. Do not sign it, the plugin appends
                       "- Gavin, via <model>" itself and will not double it up if the last
                       non-empty line is already "- Gavin, via <anything>". A body signed with a
                       different model is posted as written, with a warning.
        model          Required, --dry-run included. The name of the model you are running as,
                       e.g. claude-opus-5-5. It goes into the sign-off. Letters, digits, '.', '-',
                       '_', '/', ':' and spaces, at most 20 characters. Missing or invalid is
                       refused before any call to GitHub.
        --update       Replace the comment the url names, instead of answering it. This is how a
                       reply of your own gets corrected: paste the url of the comment to fix.
                       GitHub refuses somebody else's comment with a 403.
        --quote=enable Prefix the reply with a short quote of the original and an @mention. Default
                       is disable. Ignored where the url names a conversation rather than something
                       somebody said, where the reply is already threaded under the original, and
                       under --update.
        --dry-run      Print the exact body, signature included, and the method and path it would
                       reach, writing nothing.

        No repo= or pr= argument: the url already carries the owner, repo and ids, and asking twice
        only invites a mismatch. No comment-id= either, for the same reason: with --update the url
        is the id.

        What each url shape means, and where --update writes:

          /pull/<n>#discussion_r<id>        inline review comment, replied to inside its thread
                                            --update PATCHes pulls/comments/<id>
          /pull/<n>#issuecomment-<id>       top level PR comment, answered with a new comment
                                            --update PATCHes issues/comments/<id>
          /pull/<n>#pullrequestreview-<id>  a submitted review, answered with a new comment
                                            --update PUTs the review body
          /pull/<n>                         the pull request conversation
          /issues/<n>#issuecomment-<id>     issue comment, answered with a new comment
                                            --update PATCHes issues/comments/<id>
          /issues/<n>                       the issue conversation
          /commit/<sha>#commitcomment-<id>  commit comment
                                            --update PATCHes comments/<id>

        Only #discussion_r and #commitcomment- have a real reply endpoint. For the rest GitHub has
        no threading at all, so the best available is a new comment, which is why --quote=enable
        exists. A bare /pull/<n> or /issues/<n> names a conversation rather than a comment, so
        --update has nothing to replace there and is refused.

        Examples:
          gavin upsert-github-reply url=https://github.com/StoreFeeder/sfclassic-service/pull/1501#discussion_r3861838428 body=C:/tmp/reply.md model=claude-opus-5-5
          gavin upsert-github-reply url=https://github.com/StoreFeeder/sfclassic-service/pull/1533#discussion_r3966805067 body=C:/tmp/fix.md model=claude-opus-5-5 --update
          gavin upsert-github-reply url=https://github.com/StoreFeeder/sfclassic/pull/8998#issuecomment-5413098380 body=C:/tmp/reply.md model=claude-opus-5-5 --quote=enable
        """;

    private readonly IGitHubRunner _gh;

    public UpsertGitHubReplyPlugin() : this(new GhCliRunner())
    {
    }

    public UpsertGitHubReplyPlugin(IGitHubRunner gh)
    {
        _gh = gh;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? url = null, bodyPath = null, modelArg = null;
        var dryRun = false;
        var quote = false;
        var update = false;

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
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--update", StringComparison.OrdinalIgnoreCase))
            {
                update = true;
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
            return Fail("Missing required argument. Need: url=<github-url> body=<file.md> model=<model>");
        }

        var model = ModelName.Parse(modelArg);
        if (!model.IsValid)
        {
            return Fail(model.Refusal);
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

        if (update && target.UpdatePath is null)
        {
            return Fail($"--update has nothing to replace: {target.Describe()} is a conversation, not a comment. Paste the url of the comment you want to correct, the one with the #discussion_r, #issuecomment- or #commitcomment- fragment.");
        }

        Console.WriteLine(update
            ? $"Replacing {target.Describe()}"
            : $"Replying to {target.Describe()}");

        if (!update)
        {
            Console.WriteLine(target.IsThreaded
                ? "  threaded: the reply lands inside the original thread"
                : "  not threaded: GitHub has no reply endpoint here, so this posts a new comment");
        }

        if (quote)
        {
            if (update)
            {
                Console.WriteLine("  quote ignored: --update rewrites the comment, so there is nothing to quote it under");
            }
            else if (target.IsThreaded)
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
        var signed = Signature.Apply(body, model.Model!);
        foreach (var warning in signed.Warnings)
        {
            Console.Error.WriteLine(warning);
        }

        body = signed.Text;

        if (dryRun)
        {
            Console.WriteLine("  body that would be posted:");
            Console.WriteLine();
            Console.WriteLine(body.TrimEnd());
            Console.WriteLine();
        }

        var outcome = await target.SendAsync(_gh, body, dryRun, update);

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
