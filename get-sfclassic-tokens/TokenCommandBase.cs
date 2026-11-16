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

        Output.WriteLine(Dialogs.EditUsers(Store) ? "Users saved." : "Nothing saved.");
        return 0;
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
}
