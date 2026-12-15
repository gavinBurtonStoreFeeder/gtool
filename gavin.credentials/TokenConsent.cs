namespace Gavin.Credentials;

public sealed record ConsentRequest(CredentialService Service, IReadOnlyList<string> UserNames, string KeyHash, Requester Requester)
{
    public string UserNamesListed => string.Join(", ", UserNames);
}

public sealed record UsersRequest(CredentialService Service, string UserName, string RequesterName)
{
    public string ToastMessage => $"{RequesterName} requested a user {UserName} who does not exist. please add one";
}

public enum UsersOutcome
{
    Closed,
    Saved,
    SavedAndSend,
}

public interface ICredentialDialogs
{
    bool CanShowWindows { get; }

    void AskConsent(ConsentRequest request, CredentialStore store);

    Task<bool> ConfirmIdentityAsync(string message);

    UsersOutcome EditUsers(CredentialStore store, UsersRequest? request);

    void Toast(string title, string message);
}

public enum ConsentOutcome
{
    AlreadyGranted,
    Granted,
    Denied,
    WindowUnavailable,
}

public sealed record ConsentResult(ConsentOutcome Outcome, string GrantKey, DateTime ExpiresUtc)
{
    public bool IsApproved => Outcome is ConsentOutcome.AlreadyGranted or ConsentOutcome.Granted;

    public bool IsNewGrant => Outcome == ConsentOutcome.Granted;
}

public sealed class TokenConsent(CredentialStore store, ICredentialDialogs dialogs, Func<DateTime> utcNow, Func<Requester> detectRequester)
{
    public static readonly TimeSpan DecisionTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ShortGrant = TimeSpan.FromHours(1);
    public static readonly TimeSpan LongGrant = TimeSpan.FromHours(24);

    public Requester CurrentRequester() => detectRequester();

    public ConsentResult Ensure(CredentialService service, string userName, string presentedGrantKey) =>
        Ensure(service, [userName], presentedGrantKey);

    public ConsentResult Ensure(CredentialService service, IReadOnlyList<string> userNames, string presentedGrantKey)
    {
        var presented = presentedGrantKey.Trim();

        if (presented.Length > 0 && EarliestExpiry(service, userNames, presented) is { } existingExpiry)
            return new ConsentResult(ConsentOutcome.AlreadyGranted, presented, existingExpiry);

        if (!dialogs.CanShowWindows)
            return new ConsentResult(ConsentOutcome.WindowUnavailable, "", DateTime.MinValue);

        var newKey = GrantKeys.New();
        dialogs.AskConsent(new ConsentRequest(service, userNames, GrantKeys.Hash(newKey), detectRequester()), store);

        return EarliestExpiry(service, userNames, newKey) is { } grantedExpiry
            ? new ConsentResult(ConsentOutcome.Granted, newKey, grantedExpiry)
            : new ConsentResult(ConsentOutcome.Denied, "", DateTime.MinValue);
    }

    public static string Explain(ConsentResult result, CredentialService service, string userName) =>
        Explain(result, service, [userName]);

    public static string Explain(ConsentResult result, CredentialService service, IReadOnlyList<string> userNames)
    {
        var quoted = string.Join(", ", userNames.Select(name => $"'{name}'"));
        var forWhom = $"for {quoted}";

        return result.Outcome switch
        {
            ConsentOutcome.Denied => $"Signing in as {quoted} to {service.DisplayName()} was not approved.",
            ConsentOutcome.WindowUnavailable =>
                $"Signing in as {quoted} to {service.DisplayName()} needs approval in a window, and none can be shown here (no interactive desktop, or CI or TF_BUILD is set). "
                + $"Approve it once on the desktop with 'gavin {service.CommandName()} user={string.Join(",", userNames)}', then pass the grant key it prints as grant=<key> while it is live.",
            ConsentOutcome.AlreadyGranted => $"Grant {forWhom} is live until {result.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}.",
            _ => $"Grant: {result.GrantKey} {forWhom} on {service.DisplayName()}, valid until {result.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}. "
                + $"Pass grant={result.GrantKey} to sign in as {quoted} again without asking.",
        };
    }

    private DateTime? EarliestExpiry(CredentialService service, IReadOnlyList<string> userNames, string grantKey)
    {
        var now = utcNow();
        var grants = userNames.Select(name => store.ActiveGrant(service, name, grantKey, now)).ToList();

        return grants.All(grant => grant is not null) ? grants.Min(grant => grant!.ExpiresUtc) : null;
    }
}
