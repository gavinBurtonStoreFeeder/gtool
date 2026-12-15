using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public abstract class TokenCommandBase(
    CredentialService service,
    CredentialStore store,
    ICredentialDialogs dialogs,
    TextWriter output,
    TextWriter error)
{
    public const string TableHeader = "user\ttoken";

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

    protected async Task<int> AcquireEachAsync(
        SigninGate gate,
        TokenConsent consent,
        HttpClient http,
        TokenArguments.Acquire request,
        string tokenUrl,
        Func<StoredUser, IReadOnlyList<string>> problemsBeforeApproval,
        Func<ReleasedPassword, Dictionary<string, string>> form)
    {
        var lookup = request.Personas.IsSingle
            ? FindOrAddUser(gate, consent, request.Personas)
            : gate.FindAll(request.Personas);

        if (lookup is not UsersLookup.Found found)
            return Fail(((UsersLookup.Missing)lookup).Message);

        var problems = found.Users.SelectMany(user => problemsBeforeApproval(user.User)).ToList();

        if (problems.Count > 0)
            return Fail(string.Join(Environment.NewLine, problems));

        var signin = gate.Approve(found.Users, request.GrantKey);

        if (signin is not Signin.Approved approved)
            return Fail(((Signin.Refused)signin).Message);

        if (approved.Consent.IsNewGrant)
            Error.WriteLine(TokenConsent.Explain(approved.Consent, Service, found.Users.Select(user => user.User.Name).ToList()));

        var tokens = new List<(string AsRequested, string Token)>();

        foreach (var user in approved.Users)
        {
            switch (await TokenEndpoint.PostPasswordGrantAsync(http, tokenUrl, form(user)))
            {
                case TokenResult.Issued issued:
                    tokens.Add((user.Requested.AsRequested, issued.Token));
                    break;
                case TokenResult.Failed failed when request.Personas.IsSingle:
                    return Fail(failed.Message);
                case TokenResult.Failed failed:
                    return Fail($"The token request for '{user.Requested.AsRequested}' failed, so no token is written for any user. {failed.Message}");
                default:
                    return Fail($"Unrecognised token result for '{user.Requested.AsRequested}'.");
            }
        }

        return request.Personas.IsSingle
            ? await DeliverAsync(tokens[0].Token, request.OutFile)
            : await DeliverTableAsync(tokens, request.OutFile);
    }

    private UsersLookup FindOrAddUser(SigninGate gate, TokenConsent consent, Personas personas)
    {
        var value = personas.Values[0];
        var lookup = gate.Find(personas.Field, value);

        if (lookup is UserLookup.Found found)
            return new UsersLookup.Found([new RequestedUser(value, found.User)]);

        var missing = (UserLookup.Missing)lookup;

        if (personas.Field != PersonaField.UserName || !Dialogs.CanShowWindows)
            return new UsersLookup.Missing(missing.Message);

        var request = new UsersRequest(Service, value, consent.CurrentRequester().ProcessName);
        Dialogs.Toast("gavin token request", request.ToastMessage);

        if (Dialogs.EditUsers(Store, request) != UsersOutcome.SavedAndSend)
            return new UsersLookup.Missing($"No user '{value}' was added, so nothing was requested. {missing.Message}");

        return gate.Find(personas.Field, value) switch
        {
            UserLookup.Found added => new UsersLookup.Found([new RequestedUser(value, added.User)]),
            UserLookup.Missing stillMissing => new UsersLookup.Missing(stillMissing.Message),
            _ => new UsersLookup.Missing($"Unrecognised lookup result for '{value}'."),
        };
    }

    private async Task<int> DeliverAsync(string token, string? outFile)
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

    private async Task<int> DeliverTableAsync(IReadOnlyList<(string AsRequested, string Token)> tokens, string? outFile)
    {
        var table = string.Concat(new[] { TableHeader }.Concat(tokens.Select(row => $"{row.AsRequested}\t{row.Token}")).Select(line => line + "\n"));

        if (outFile is null)
        {
            Output.Write(table);
            return 0;
        }

        await File.WriteAllTextAsync(outFile, table);
        Output.WriteLine($"Tokens for {tokens.Count} users written to {outFile}");
        return 0;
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

        Output.WriteLine();
        Output.WriteLine($"Several users in one request: gavin {Service.CommandName()} user=<name>,<name> [env=<name>] [--out <file>] prints a TSV with a '{TableHeader.Replace("\t", "<TAB>")}' header row and one row per user, after one approval.");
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
