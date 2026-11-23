using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public sealed class RestTokenCommand(
    CredentialStore store,
    ICredentialDialogs dialogs,
    TokenConsent consent,
    HttpClient http,
    SettingsLoad<SfClassicRestApiOptions> settings,
    string helpText,
    TextWriter output,
    TextWriter error)
    : TokenCommandBase(CredentialService.Rest, store, dialogs, output, error)
{
    private readonly SigninGate _gate = new(CredentialService.Rest, store, consent);

    public async Task<int> RunAsync(string[] args)
    {
        switch (TokenArguments.Parse(args, Service))
        {
            case TokenArguments.Rejected rejected:
                return Fail(rejected.Message);
            case TokenArguments.ShowHelp:
                Output.WriteLine(helpText);
                return 0;
            case TokenArguments.ListUsers:
                PrintUsers(Store.Users(Service));
                PrintEndpoints();
                return 0;
            case TokenArguments.EditUsers:
                return await EditUsersAsync();
            case TokenArguments.Acquire acquire:
                return await AcquireAsync(acquire);
            default:
                return Fail("Unrecognised arguments.");
        }
    }

    protected override string Describe(StoredUser user)
    {
        var internalNote = string.IsNullOrEmpty(user.InternalUserAccountGuid) ? "" : "  (internal user)";
        return $"  {user.Name}: {user.Email}  account {user.AccountGuid}{internalNote}";
    }

    private void PrintEndpoints()
    {
        if (settings is not SettingsLoad<SfClassicRestApiOptions>.Loaded loaded)
            return;

        Output.WriteLine();

        if (!string.IsNullOrEmpty(loaded.Options.TokenEndpoint))
            Output.WriteLine($"Default endpoint: {loaded.Options.TokenEndpoint}");

        if (loaded.Options.Environments.Count == 0)
            return;

        Output.WriteLine("Environments:");

        foreach (var (key, url) in loaded.Options.Environments)
            Output.WriteLine($"  {key}: {url}");
    }

    private async Task<int> AcquireAsync(TokenArguments.Acquire request)
    {
        if (settings is not SettingsLoad<SfClassicRestApiOptions>.Loaded loaded)
            return Fail(((SettingsLoad<SfClassicRestApiOptions>.Unusable)settings).Message);

        var endpoint = ResolveEndpoint(loaded.Options, request.Environment);

        if (endpoint is not EndpointChoice.Chosen chosen)
            return Fail(((EndpointChoice.Unknown)endpoint).Message);

        var lookup = FindOrAddUser(_gate, consent, request.User, request.Email);

        if (lookup is not UserLookup.Found found)
            return Fail(((UserLookup.Missing)lookup).Message);

        var user = found.User;

        if (string.IsNullOrEmpty(user.AccountGuid))
            return Fail($"No AccountGuid stored for '{user.Email}'. The V2 REST API sends it as client_id and rejects the request without it.");

        if (!Guid.TryParse(user.AccountGuid, out _))
            return Fail($"AccountGuid '{user.AccountGuid}' for '{user.Email}' is not a GUID. The provider rejects a non-GUID client_id as invalid_client.");

        var signin = _gate.Approve(user, request.GrantKey);

        if (signin is not Signin.Approved approved)
            return Fail(((Signin.Refused)signin).Message);

        AnnounceNewGrant(approved.Consent, user.Name);

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = user.Email,
            ["password"] = approved.Password,
            ["client_id"] = user.AccountGuid,
        };

        if (!string.IsNullOrEmpty(user.InternalUserAccountGuid))
            form["internal_client_id"] = user.InternalUserAccountGuid;

        return await TokenEndpoint.PostPasswordGrantAsync(http, chosen.Url, form) switch
        {
            TokenResult.Issued issued => await DeliverAsync(issued.Token, request.OutFile),
            TokenResult.Failed failed => Fail(failed.Message),
            _ => Fail("Unrecognised token result."),
        };
    }

    private static EndpointChoice ResolveEndpoint(SfClassicRestApiOptions options, string? environment)
    {
        if (environment is null)
        {
            return string.IsNullOrEmpty(options.TokenEndpoint)
                ? new EndpointChoice.Unknown($"No default {SfClassicRestApiOptions.CONFIG_PATH}:TokenEndpoint configured. Pass env=<name> or set one.")
                : new EndpointChoice.Chosen(options.TokenEndpoint);
        }

        if (options.Environments.TryGetValue(environment, out var url) && !string.IsNullOrEmpty(url))
            return new EndpointChoice.Chosen(url);

        var known = options.Environments.Count == 0 ? "(none configured)" : string.Join(", ", options.Environments.Keys);
        return new EndpointChoice.Unknown($"No environment '{environment}'. Known: {known}");
    }

    private abstract record EndpointChoice
    {
        private EndpointChoice()
        {
        }

        public sealed record Chosen(string Url) : EndpointChoice;

        public sealed record Unknown(string Message) : EndpointChoice;
    }
}
