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

        return await AcquireEachAsync(
            _gate,
            consent,
            http,
            request,
            chosen.Url,
            _ => [],
            released => new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["username"] = released.Requested.User.Email,
                ["password"] = released.Password,
                ["scope"] = request.Scope ?? loaded.Options.Scopes,
                ["client_id"] = loaded.Options.ClientId,
            });
    }
}
