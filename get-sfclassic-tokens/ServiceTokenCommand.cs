using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public sealed class ServiceTokenCommand(
    CredentialStore store,
    ICredentialDialogs dialogs,
    TokenConsent consent,
    HttpClient http,
    SettingsLoad<SfClassicServiceAdapterOptions> settings,
    string helpText,
    TextWriter output,
    TextWriter error)
    : TokenCommandBase(CredentialService.Service, store, dialogs, output, error)
{
    private readonly SigninGate _gate = new(CredentialService.Service, store, consent);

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
                PrintEndpoints(settings, options => options.ToEndpoints());
                return 0;
            case TokenArguments.EditUsers:
                return await EditUsersAsync();
            case TokenArguments.Acquire acquire:
                return await AcquireAsync(acquire);
            default:
                return Fail("Unrecognised arguments.");
        }
    }

    private async Task<int> AcquireAsync(TokenArguments.Acquire request)
    {
        if (settings is not SettingsLoad<SfClassicServiceAdapterOptions>.Loaded loaded)
            return Fail(((SettingsLoad<SfClassicServiceAdapterOptions>.Unusable)settings).Message);

        var endpoint = loaded.Options.ToEndpoints().Resolve(request.Environment);

        if (endpoint is not EndpointChoice.Chosen chosen)
            return Fail(((EndpointChoice.Unknown)endpoint).Message);

        var lookup = FindOrAddUser(_gate, consent, request.User, request.Email);

        if (lookup is not UserLookup.Found found)
            return Fail(((UserLookup.Missing)lookup).Message);

        var signin = _gate.Approve(found.User, request.GrantKey);

        if (signin is not Signin.Approved approved)
            return Fail(((Signin.Refused)signin).Message);

        AnnounceNewGrant(approved.Consent, approved.User.Name);

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = approved.User.Email,
            ["password"] = approved.Password,
            ["scope"] = request.Scope ?? loaded.Options.Scopes,
            ["client_id"] = loaded.Options.ClientId,
        };

        return await TokenEndpoint.PostPasswordGrantAsync(http, chosen.Url, form) switch
        {
            TokenResult.Issued issued => await DeliverAsync(issued.Token, request.OutFile),
            TokenResult.Failed failed => Fail(failed.Message),
            _ => Fail("Unrecognised token result."),
        };
    }
}
