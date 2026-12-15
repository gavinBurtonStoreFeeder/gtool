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

public sealed record RequestedUser(string AsRequested, StoredUser User);

public abstract record UsersLookup
{
    private UsersLookup()
    {
    }

    public sealed record Found(IReadOnlyList<RequestedUser> Users) : UsersLookup;

    public sealed record Missing(string Message) : UsersLookup;
}

public sealed record ReleasedPassword(RequestedUser Requested, string Password)
{
    public override string ToString() => $"ReleasedPassword({Requested.User.Name})";
}

public abstract record Signin
{
    private Signin()
    {
    }

    public sealed record Approved(IReadOnlyList<ReleasedPassword> Users, ConsentResult Consent) : Signin
    {
        public override string ToString() => $"Approved({string.Join(", ", Users.Select(user => user.Requested.User.Name))})";
    }

    public sealed record Refused(string Message) : Signin;
}

public sealed class SigninGate(CredentialService service, CredentialStore store, TokenConsent consent)
{
    public UserLookup Find(PersonaField field, string value)
    {
        var users = store.Users(service);
        var command = service.CommandName();

        if (field == PersonaField.UserName)
        {
            var byName = users.FirstOrDefault(user => string.Equals(user.Name, value, StringComparison.OrdinalIgnoreCase));

            return byName is not null
                ? new UserLookup.Found(byName)
                : new UserLookup.Missing($"No user '{value}'. Run 'gavin {command} list' to see available users, or 'gavin {command} users' to add one.");
        }

        var byEmail = users.FirstOrDefault(user => string.Equals(user.Email, value, StringComparison.OrdinalIgnoreCase));

        return byEmail is not null
            ? new UserLookup.Found(byEmail)
            : new UserLookup.Missing($"No user with email '{value}'. Run 'gavin {command} list' to see available users, or 'gavin {command} users' to add one.");
    }

    public UsersLookup FindAll(Personas personas)
    {
        var found = new List<RequestedUser>();
        var missing = new List<string>();

        foreach (var value in personas.Values)
        {
            if (Find(personas.Field, value) is UserLookup.Found user)
                found.Add(new RequestedUser(value, user.User));
            else
                missing.Add($"'{value}'");
        }

        if (missing.Count == 0)
            return new UsersLookup.Found(found);

        var command = service.CommandName();
        var kind = personas.Field == PersonaField.Email ? "with email" : "named";

        return new UsersLookup.Missing(
            $"No user {kind} {string.Join(", ", missing)}, so nothing was requested for any user. "
            + $"Run 'gavin {command} list' to see available users, or 'gavin {command} users' to add them.");
    }

    public Signin Approve(IReadOnlyList<RequestedUser> users, string presentedGrantKey)
    {
        var names = users.Select(user => user.User.Name).ToList();
        var decision = consent.Ensure(service, names, presentedGrantKey);

        if (!decision.IsApproved)
            return new Signin.Refused(TokenConsent.Explain(decision, service, names));

        var released = new List<ReleasedPassword>();

        foreach (var user in users)
        {
            if (store.PasswordForTokenRequest(service, user.User.Name) is not PasswordLookup.Found found)
                return new Signin.Refused(users.Count == 1
                    ? $"No password is stored for '{user.User.Name}'. Run 'gavin {service.CommandName()} users' and enter one."
                    : $"No password is stored for '{user.User.Name}', so nothing was requested for any user. Run 'gavin {service.CommandName()} users' and enter one.");

            released.Add(new ReleasedPassword(user, found.Password));
        }

        return new Signin.Approved(released, decision);
    }
}
