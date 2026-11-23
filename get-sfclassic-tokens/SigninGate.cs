using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public abstract record UserLookup
{
    private UserLookup()
    {
    }

    public sealed record Found(StoredUser User) : UserLookup;

    public sealed record Missing(string Message) : UserLookup;
}

public abstract record Signin
{
    private Signin()
    {
    }

    public sealed record Approved(StoredUser User, string Password, ConsentResult Consent) : Signin
    {
        public override string ToString() => $"Approved({User.Name})";
    }

    public sealed record Refused(string Message) : Signin;
}

public sealed class SigninGate(CredentialService service, CredentialStore store, TokenConsent consent)
{
    public UserLookup Find(string? userName, string? email)
    {
        var users = store.Users(service);
        var command = service.CommandName();

        if (userName is not null)
        {
            var byName = users.FirstOrDefault(user => string.Equals(user.Name, userName, StringComparison.OrdinalIgnoreCase));

            return byName is not null
                ? new UserLookup.Found(byName)
                : new UserLookup.Missing($"No user '{userName}'. Run 'gavin {command} list' to see available users, or 'gavin {command} users' to add one.");
        }

        var byEmail = users.FirstOrDefault(user => string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase));

        return byEmail is not null
            ? new UserLookup.Found(byEmail)
            : new UserLookup.Missing($"No user with email '{email}'. Run 'gavin {command} list' to see available users, or 'gavin {command} users' to add one.");
    }

    public Signin Approve(StoredUser user, string presentedGrantKey)
    {
        var decision = consent.Ensure(service, user.Name, presentedGrantKey);

        if (!decision.IsApproved)
            return new Signin.Refused(TokenConsent.Explain(decision, service, user.Name));

        return store.PasswordForTokenRequest(service, user.Name) switch
        {
            PasswordLookup.Found found => new Signin.Approved(user, found.Password, decision),
            _ => new Signin.Refused($"No password is stored for '{user.Name}'. Run 'gavin {service.CommandName()} users' and enter one."),
        };
    }
}
