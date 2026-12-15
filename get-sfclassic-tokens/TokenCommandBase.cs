using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public abstract class TokenCommandBase(
    CredentialService service,
    CredentialStore store,
    ICredentialDialogs dialogs,
    TextWriter output,
    TextWriter error)
{
    protected CredentialService Service { get; } = service;

    protected CredentialStore Store { get; } = store;

    protected ICredentialDialogs Dialogs { get; } = dialogs;

    protected TextWriter Output { get; } = output;

    protected TextWriter Error { get; } = error;

    protected int Fail(string message)
    {
        Error.WriteLine(message);
        return 1;
    }

    protected async Task<int> EditUsersAsync()
    {
        var command = Service.CommandName();

        if (!Dialogs.CanShowWindows)
            return Fail($"'gavin {command} users' opens a window, and none can be shown here (no interactive desktop, or CI or TF_BUILD is set).");

        if (!await Dialogs.ConfirmIdentityAsync("Open the gavin token users window"))
            return Fail("Opening the users window was not confirmed.");

        Output.WriteLine(Dialogs.EditUsers(Store, null) == UsersOutcome.Closed ? "Nothing saved." : "Users saved.");
        return 0;
    }

    protected UserLookup FindOrAddUser(SigninGate gate, TokenConsent consent, string? userName, string? email)
    {
        var lookup = gate.Find(userName, email);

        if (lookup is not UserLookup.Missing missing || userName is null || !Dialogs.CanShowWindows)
            return lookup;

        var request = new UsersRequest(Service, userName, consent.CurrentRequester().ProcessName);
        Dialogs.Toast("gavin token request", request.ToastMessage);

        if (Dialogs.EditUsers(Store, request) != UsersOutcome.SavedAndSend)
            return new UserLookup.Missing($"No user '{userName}' was added, so nothing was requested. {missing.Message}");

        return gate.Find(userName, email);
    }

    protected async Task<int> DeliverAsync(string token, string? outFile)
    {
        if (outFile is null)
        {
            Output.Write(token);
            return 0;
        }

        await File.WriteAllTextAsync(outFile, token);
        Output.WriteLine($"Token written to {outFile}");
        return 0;
    }

    protected void AnnounceNewGrant(ConsentResult consent, string userName)
    {
        if (consent.IsNewGrant)
            Error.WriteLine(TokenConsent.Explain(consent, Service, userName));
    }

    protected void PrintUsers(IReadOnlyList<StoredUser> users)
    {
        if (users.Count == 0)
        {
            Output.WriteLine($"No users configured. Run 'gavin {Service.CommandName()} users' to add one.");
            return;
        }

        Output.WriteLine("Available users:");
        Output.WriteLine();

        foreach (var user in users)
            Output.WriteLine(Describe(user));
    }

    protected virtual string Describe(StoredUser user) => $"  {user.Name}: {user.Email}";

    protected void PrintEndpoints<TOptions>(SettingsLoad<TOptions> settings, Func<TOptions, TokenEndpoints> endpoints)
    {
        switch (settings)
        {
            case SettingsLoad<TOptions>.Loaded loaded:
                endpoints(loaded.Options).Print(Output);
                break;
            case SettingsLoad<TOptions>.Unusable unusable:
                Error.WriteLine($"Endpoints not listed: {unusable.Message}");
                break;
        }
    }
}
