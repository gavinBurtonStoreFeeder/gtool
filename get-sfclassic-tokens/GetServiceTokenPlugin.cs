using Gavin.Credentials;
using Gavin.Sdk;

namespace Gavin.Plugins.SfClassicTokens;

public sealed class GetServiceTokenPlugin : IGavinPlugin
{
    public string Command => "get-sfclassic-service-token";
    public string Description => "Acquire a bearer token for sfclassic-service via password grant, after Windows Hello approval";

    public string HelpText => """
        Usage:
          gavin get-sfclassic-service-token user=<name>[,<name>...] [env=<name>] [scope=<scopes>] [grant=<key>] [--out <file>]
          gavin get-sfclassic-service-token email=<email>[,<email>...] [env=<name>] [scope=<scopes>] [grant=<key>] [--out <file>]
          gavin get-sfclassic-service-token list
          gavin get-sfclassic-service-token users
          gavin get-sfclassic-service-token help

        user=    Name of the user, as shown by list (e.g. 3pl, kaaj-multi-admin), or a
                 comma-separated list of names (e.g. user=3pl,kaaj-multi-admin).
        email=   Email of the user to authenticate as, or a comma-separated list of emails.
        env=     Named token endpoint from SfClassicServiceAdapter:Environments (e.g. local for a
                 local identity provider on http://localhost:5000, dev for auth-dev). Omit to use
                 SfClassicServiceAdapter:TokenEndpoint. An unknown name is refused before any
                 window, HTTP call or decryption, naming the known environments.
        scope=   Space-separated scopes to request, overriding the configured default.
                 The scope determines the token's audience, so a token for one API is
                 rejected by another: use "sf.paperwork.api sf.user" for the Paperwork API.
        grant=   Grant key printed by an earlier approval (--grant <key> also works). A live key
                 for the same user and service skips the approval window until it expires.
        list     Show available users (names and emails, never passwords), then the default
                 endpoint and each environment as "<name>: <url>". Needs no approval.
        users    Open the users window to add, edit and remove users for both token commands
                 and to revoke grants. Confirmed with Windows Hello. A blank password keeps
                 the stored one.
        --out    Write the token, or the TSV for several users, to a file instead of stdout.

        Several users: user=a,b (or email=x,y) asks for every user in one request. env=, scope=
        and grant= apply to all of them. The output is a TSV: a header row "user<TAB>token", then
        one row per user in the order given, with the name exactly as given. One approval window
        lists every user, one Windows Hello confirmation approves them all, and the one grant key
        it prints works for that same set. It is all or nothing: an unknown user, an unknown env=,
        an empty entry or a name given twice is refused before any window, HTTP call or
        decryption (an unknown user in a list opens no users window), and if any token request
        fails the command exits 1, names that user, and writes no token for any user.

        Approval: a request without a live grant opens a window naming the requesting process,
        its ancestors and working directory, confirmed with Windows Hello. Approving prints a
        grant key on stderr, valid for 1 hour or 24 hours as chosen. A key works only for the users
        and service it was issued for. The window closes itself after 5 minutes.

        With no interactive desktop, or with CI or TF_BUILD set, a request without a live grant
        fails with instructions instead of waiting. An unknown user=<name> raises a toast and opens
        the users window with that name filled in; Save and send saves it and continues the request
        through the normal approval window and Windows Hello, while closing the window fails the request.
        With no desktop it fails naming 'users'.

        Passwords live encrypted with Windows DPAPI for the current Windows user in
        %APPDATA%\StoreFeeder\gavin\credentials.db, shared with get-sfclassic-rest-token. No
        password is ever written to a file or log. TokenEndpoint, Environments, ClientId and Scopes come from
        appsettings.json, overridden by an optional appsettings.Local.json.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var directory = Path.GetDirectoryName(typeof(GetServiceTokenPlugin).Assembly.Location)!;
        var store = CredentialStore.OpenDefault();
        var dialogs = new WindowDialogs();
        var consent = new TokenConsent(store, dialogs, () => DateTime.UtcNow, Requester.Detect);

        using var http = new HttpClient();

        var command = new ServiceTokenCommand(
            store,
            dialogs,
            consent,
            http,
            TokenSettingsFile.LoadService(directory),
            HelpText,
            Console.Out,
            Console.Error);

        return await command.RunAsync(args);
    }
}
