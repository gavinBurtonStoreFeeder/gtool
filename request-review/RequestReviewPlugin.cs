using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.RequestReview;

public sealed class RequestReviewPlugin : IGavinPlugin
{
    public string Command => "request-review";

    public string Description => "Request or re-request a review on a GitHub pull request, and confirm it was recorded";

    public string HelpText => """
        Usage:
          gavin request-review url=<pr url> --reviewer=<login>
          gavin request-review url=<pr url> --reviewer=<login> --reviewer=<login>
          gavin request-review url=<pr url> --copilot
          gavin request-review url=<pr url> --reviewer=<login> --remove
          gavin request-review url=<pr url> --copilot --dry-run

        url           The browser url of the pull request, /<owner>/<repo>/pull/<number>. No repo=
                      or pr= argument: the url already carries both and asking twice invites a
                      mismatch.
        --reviewer    A GitHub login to ask. Repeatable, and mixable with --copilot.
        --copilot     Ask GitHub Copilot, without having to know which of its three logins the
                      request endpoint accepts. See below.
        --remove      Withdraw the request instead of making it. DELETE on the same endpoint.
        --dry-run     Print what it would send and the per-reviewer decision, writing nothing.

        What it does before writing. It reads the pull request and its reviews first, so each
        reviewer is decided rather than blanket-sent:

          already requested and still pending   no-op, nothing is sent, because GitHub will not
                                                re-notify someone whose request is outstanding
          has reviewed before                   sent, which is the case this command exists for
          never asked and has not reviewed      sent
          not a collaborator                    the 422 is reported with the login that was sent

        Copilot has three logins, and they are not interchangeable:

          copilot-pull-request-reviewer         what latestReviews[].author.login reports
          copilot-pull-request-reviewer[bot]    the only one the request endpoint accepts
          Copilot                               what the timeline reports it as

        Sending the first returns 422 "Reviews may only be requested from collaborators". --copilot
        sends the second and verifies against the third, so no caller has to know any of this. Any
        of the three given to --reviewer is understood and corrected.

        How a request is confirmed. The 200 is not trusted, and neither is requested_reviewers:
        a bot reviewer is accepted, queued and then absent from that field, so a check that reads it
        reports a successful Copilot request as a failure. Instead the issue timeline is read before
        and after the write, and a reviewer is confirmed when a review_requested event naming it has
        appeared. That comparison needs no clock, so it cannot be fooled by an older event or by this
        machine's time differing from GitHub's.

        Under --remove, confirmation is the pending list instead, since a withdrawal leaves no
        timeline event of its own. A bot's removal cannot be confirmed either way, because a bot is
        never in that list to begin with, and the run says so rather than claiming success.

        Teams are not supported. The endpoint takes them under a separate team_reviewers key with
        slugs rather than logins, which is a different enough shape to be its own thing.

        Examples:
          gavin request-review url=https://github.com/StoreFeeder/sfclassic/pull/9197 --copilot
          gavin request-review url=https://github.com/StoreFeeder/sfclassic-service/pull/1501 --reviewer=NeilRobinsonSF
          gavin request-review url=https://github.com/StoreFeeder/sfclassic/pull/9197 --reviewer=JoeNoble92 --remove
        """;

    private readonly IGitHubRunner _gh;

    public RequestReviewPlugin() : this(new GhCliRunner())
    {
    }

    public RequestReviewPlugin(IGitHubRunner gh)
    {
        _gh = gh;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? url = null;
        var reviewers = new List<ReviewerIdentity>();
        var remove = false;
        var dryRun = false;

        foreach (var arg in args)
        {
            if (arg.StartsWith("url=", StringComparison.OrdinalIgnoreCase))
            {
                url = arg[4..];
            }
            else if (arg.StartsWith("--reviewer=", StringComparison.OrdinalIgnoreCase))
            {
                var login = arg[11..];
                if (string.IsNullOrWhiteSpace(login))
                {
                    return Fail("--reviewer needs a login, for example --reviewer=NeilRobinsonSF.");
                }

                Add(reviewers, ReviewerIdentity.For(login));
            }
            else if (arg.Equals("--copilot", StringComparison.OrdinalIgnoreCase))
            {
                Add(reviewers, ReviewerIdentity.Copilot);
            }
            else if (arg.Equals("--remove", StringComparison.OrdinalIgnoreCase))
            {
                remove = true;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return Fail($"Unrecognised argument '{arg}'.");
            }
        }

        if (url is null)
        {
            return Fail("Missing required argument. Need: url=<pr url> and at least one --reviewer= or --copilot");
        }

        if (reviewers.Count == 0)
        {
            return Fail("No reviewer given. Add --reviewer=<login>, repeatable, or --copilot.");
        }

        var parse = PullRequestUrlParser.Parse(url);
        if (!parse.IsRecognised)
        {
            return Fail(parse.Message);
        }

        var pullRequest = parse.PullRequest!;

        var stateRead = await ReviewStateReader.ReadAsync(_gh, pullRequest);
        if (!stateRead.IsSuccess)
        {
            return Fail(stateRead.Message);
        }

        var state = stateRead.State!;

        Console.WriteLine(remove
            ? $"Withdrawing review requests on {pullRequest.Describe()}"
            : $"Requesting review on {pullRequest.Describe()}");

        var decisions = reviewers
            .Select(reviewer => remove ? DecideRemoval(reviewer, state) : ReviewerDecisions.Decide(reviewer, state))
            .ToList();

        foreach (var decision in decisions)
        {
            Console.WriteLine($"  {decision.Reviewer.Describe()}: {(decision.ShouldSend ? "send" : "no-op")}, {decision.Reason}");
        }

        var sending = decisions.Where(decision => decision.ShouldSend).Select(decision => decision.Reviewer).ToList();

        if (sending.Count == 0)
        {
            Console.WriteLine("Done: nothing to send, every reviewer was already in the state you asked for.");
            return 0;
        }

        var method = remove ? "DELETE" : "POST";
        var body = BuildBody(sending);

        if (dryRun)
        {
            Console.WriteLine($"  would send {method} {pullRequest.RequestedReviewersPath}");
            Console.WriteLine($"  body: {body}");
            Console.WriteLine("Done: dry run, nothing was sent.");
            return 0;
        }

        var before = remove
            ? TimelineRead.Found([])
            : await ReviewStateReader.ReadRequestEventsAsync(_gh, pullRequest);

        if (!before.IsSuccess)
        {
            return Fail(before.Message);
        }

        var sent = await _gh.SendJsonAsync(pullRequest.RequestedReviewersPath, method, body);

        if (sent.ExitCode != 0)
        {
            return Fail(DescribeFailure(sent, sending));
        }

        return remove
            ? await ConfirmRemovalAsync(pullRequest, sending)
            : await ConfirmRequestAsync(pullRequest, sending, before.Events!);
    }

    private static ReviewerDecision DecideRemoval(ReviewerIdentity reviewer, PullRequestReviewState state)
    {
        if (state.PendingReviewerLogins.Any(reviewer.MatchesPendingLogin))
        {
            return new ReviewerDecision(reviewer, true, "request is outstanding, so there is one to withdraw");
        }

        if (reviewer.IsBot)
        {
            return new ReviewerDecision(reviewer, true,
                "bot reviewers are never listed as pending, so the withdrawal is sent unchecked");
        }

        return new ReviewerDecision(reviewer, false, "no request outstanding, so there is nothing to withdraw");
    }

    private async Task<int> ConfirmRequestAsync(
        PullRequestRef pullRequest,
        IReadOnlyList<ReviewerIdentity> sent,
        IReadOnlyList<ReviewRequestEvent> before)
    {
        var after = await ReviewStateReader.ReadRequestEventsAsync(_gh, pullRequest);

        if (!after.IsSuccess)
        {
            Console.Error.WriteLine($"Sent, but could not confirm: {after.Message}");
            return 1;
        }

        var unconfirmed = new List<ReviewerIdentity>();

        foreach (var reviewer in sent)
        {
            var wasThere = before.Count(evt => reviewer.MatchesTimelineLogin(evt.ReviewerLogin));
            var isThere = after.Events!.Count(evt => reviewer.MatchesTimelineLogin(evt.ReviewerLogin));

            if (isThere > wasThere)
            {
                Console.WriteLine($"  confirmed: {reviewer.Describe()} has a new review_requested event");
            }
            else
            {
                unconfirmed.Add(reviewer);
                Console.Error.WriteLine($"  NOT confirmed: {reviewer.Describe()} gained no review_requested event");
            }
        }

        if (unconfirmed.Count > 0)
        {
            Console.Error.WriteLine(
                $"FAIL: GitHub accepted the call but recorded no request for {string.Join(", ", unconfirmed.Select(reviewer => reviewer.Describe()))}.");
            return 1;
        }

        Console.WriteLine($"Done: requested {string.Join(", ", sent.Select(reviewer => reviewer.Describe()))}.");
        return 0;
    }

    private async Task<int> ConfirmRemovalAsync(PullRequestRef pullRequest, IReadOnlyList<ReviewerIdentity> sent)
    {
        var stateRead = await ReviewStateReader.ReadAsync(_gh, pullRequest);

        if (!stateRead.IsSuccess)
        {
            Console.Error.WriteLine($"Sent, but could not confirm: {stateRead.Message}");
            return 1;
        }

        var pending = stateRead.State!.PendingReviewerLogins;
        var stillThere = new List<ReviewerIdentity>();

        foreach (var reviewer in sent)
        {
            if (reviewer.IsBot)
            {
                Console.WriteLine(
                    $"  unconfirmable: {reviewer.Describe()} is never listed as pending, so its removal cannot be read back");
                continue;
            }

            if (pending.Any(reviewer.MatchesPendingLogin))
            {
                stillThere.Add(reviewer);
                Console.Error.WriteLine($"  NOT confirmed: {reviewer.Describe()} is still pending");
            }
            else
            {
                Console.WriteLine($"  confirmed: {reviewer.Describe()} is no longer pending");
            }
        }

        if (stillThere.Count > 0)
        {
            Console.Error.WriteLine(
                $"FAIL: GitHub accepted the call but {string.Join(", ", stillThere.Select(reviewer => reviewer.Describe()))} is still requested.");
            return 1;
        }

        Console.WriteLine($"Done: withdrew {string.Join(", ", sent.Select(reviewer => reviewer.Describe()))}.");
        return 0;
    }

    public static string BuildBody(IReadOnlyList<ReviewerIdentity> reviewers)
    {
        var logins = reviewers.Select(reviewer => reviewer.RequestLogin).ToArray();
        return JsonSerializer.Serialize(new Dictionary<string, string[]> { ["reviewers"] = logins });
    }

    private static string DescribeFailure(GhResult result, IReadOnlyList<ReviewerIdentity> sending)
    {
        var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        var trimmed = detail.Trim();

        if (trimmed.Contains("only be requested from collaborators", StringComparison.OrdinalIgnoreCase))
        {
            var names = string.Join(", ", sending.Select(reviewer => reviewer.RequestLogin));
            return $"GitHub refused the logins it was sent ({names}): {trimmed} A login that is correct elsewhere is not always the one this endpoint takes, which is what --copilot exists for.";
        }

        return $"Request failed: {trimmed}";
    }

    private static void Add(List<ReviewerIdentity> reviewers, ReviewerIdentity reviewer)
    {
        if (!reviewers.Any(existing => existing.RequestLogin.Equals(reviewer.RequestLogin, StringComparison.OrdinalIgnoreCase)))
        {
            reviewers.Add(reviewer);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
