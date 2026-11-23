using Gavin.Credentials;
using Gavin.Sdk;

namespace Gavin.Plugins.SfClassicTokens;

public sealed class GetRestTokenPlugin : IGavinPlugin
{
    public string Command => "get-sfclassic-rest-token";
    public string Description => "Acquire a bearer token for the V2 REST API (StoreFeederAPIRest) via password grant, after Windows Hello approval";

    public string HelpText => """
        Usage:
          gavin get-sfclassic-rest-token user=<name> [env=<name>] [grant=<key>] [--out <file>]
          gavin get-sfclassic-rest-token email=<email> [env=<name>] [grant=<key>] [--out <file>]
          gavin get-sfclassic-rest-token list
          gavin get-sfclassic-rest-token users
          gavin get-sfclassic-rest-token help

        user=    Name of the user, as shown by list (e.g. kaaj-multi-admin).
        email=   Email of the user to authenticate as.
        env=     Named token endpoint from SfClassicRestApi:Environments (e.g. local, dev).
                 Omit to use SfClassicRestApi:TokenEndpoint.
        grant=   Grant key printed by an earlier approval (--grant <key> also works). A live key
                 for the same user and service skips the approval window until it expires.
        list     Show available users, their account GUIDs and the environments: never
                 passwords. Needs no approval.
        users    Open the users window to add, edit and remove users for both token commands
                 and to revoke grants. Confirmed with Windows Hello. A blank password keeps
                 the stored one.
        --out    Write the token to a file instead of stdout.

        This is the V2 REST API, not sfclassic-service. It posts to the OWIN /Token endpoint
        with grant_type=password and client_id set to the user's account GUID; the provider
        rejects the request outright if client_id is absent or is not a GUID. A user with an
        internal user account GUID also sends it as internal_client_id.

        Approval: a request without a live grant opens a window naming the requesting process,
        its ancestors and working directory, confirmed with Windows Hello. Approving prints a
        grant key on stderr, valid for 1 hour or 24 hours as chosen. A key works only for the
        user and service it was issued for. The window closes itself after 5 minutes.

        With no interactive desktop, or with CI or TF_BUILD set, a request without a live grant
        fails with instructions instead of waiting. An unknown user=<name> raises a toast and opens
        the users window with that name filled in; Save and send saves it and continues the request
        through the normal approval window and Windows Hello, while closing the window fails the request.
        With no desktop it fails naming 'users'.

        Passwords live encrypted with Windows DPAPI for the current Windows user in
        %APPDATA%\StoreFeeder\gavin\credentials.db, shared with get-sfclassic-service-token. No
        password is ever written to a file or log. TokenEndpoint and Environments come from
        appsettings.json, overridden by an optional appsettings.Local.json.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var directory = Path.GetDirectoryName(typeof(GetRestTokenPlugin).Assembly.Location)!;
        var store = CredentialStore.OpenDefault();
        var dialogs = new WindowDialogs();
        var consent = new TokenConsent(store, dialogs, () => DateTime.UtcNow, Requester.Detect);

        using var http = new HttpClient();

        var command = new RestTokenCommand(
            store,
            dialogs,
            consent,
            http,
            TokenSettingsFile.LoadRest(directory),
            HelpText,
            Console.Out,
            Console.Error);

        return await command.RunAsync(args);
    }
}
