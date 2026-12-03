using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.BetterAuthSignIn;

public sealed class BetterAuthSignInPlugin : IGavinPlugin
{
    public const int EXIT_SIGNED_IN = 0;
    public const int EXIT_REFUSED = 1;
    public const int EXIT_BAD_ARGUMENTS = 2;

    private readonly Func<IReadOnlyDictionary<string, Persona>> _loadPersonas;
    private readonly Func<HttpMessageHandler> _createHandler;

    public BetterAuthSignInPlugin()
        : this(
            () => PersonaDirectory.LoadFromUserSecrets(),
            () => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    public BetterAuthSignInPlugin(Func<IReadOnlyDictionary<string, Persona>> loadPersonas, Func<HttpMessageHandler> createHandler)
    {
        _loadPersonas = loadPersonas;
        _createHandler = createHandler;
    }

    public string Command => "betterauth-sign-in";
    public string Description => "Sign a test persona in to a BetterAuth OAuth client and write the access token to a file";

    public string HelpText => $$"""
        Signs a test persona in to the StoreFeeder identity provider (BetterAuth), approves
        consent, exchanges the code with PKCE and writes the access token to a file, so an
        agent holds a real user-mode token without ever seeing a password.

        Usage:
          gavin betterauth-sign-in user=<persona> client_id=<id> client_secret_file=<file> redirect_uri=<uri> --out <file> [resource=<aud>] [scope=<scopes>] [authority=<url>] [--claims]
          gavin betterauth-sign-in email=<email> client_id=<id> client_secret_file=<file> redirect_uri=<uri> --out <file> ...
          gavin betterauth-sign-in help

        Arguments:
          user=                Persona name, the key in the user-secrets config (for example kaaj-multi-admin).
                               Read from {{PersonaDirectory.StoreDescription}}.
          email=               Persona email, an alternative to user=. Give one of the two.
          client_id=           The OAuth client id. Optional when the secret file is JSON carrying clientId;
                               if both are given they must match.
          client_secret_file=  A file holding either the bare secret or JSON { "clientId": ..., "secret": ... }.
                               The secret is never taken on the command line.
          redirect_uri=        A redirect uri registered on the client. Never contacted; only its code is read.
          resource=            Audience. Sent on both the authorise and token requests. BetterAuth issues a JWT
                               access token for a confidential client only when a resource is present.
          scope=               Space-separated scopes. Default: openid profile email offline_access.
          authority=           BetterAuth auth base url. Default: http://localhost:3000/api/auth.
          --out <file>         Required. Receives the access token only, with no trailing newline.
          --claims             Also print the token's decoded payload. The signature is never printed.

        Flow: sign-in/email, oauth2/authorize (cookie, no redirects, S256 PKCE, state), oauth2/consent
        when the authorise answer is the consent page, state check, oauth2/token.

        Output and exit codes:
          0  Token written. Prints "Token written to <file>" and, with --claims, the payload.
          1  The identity provider refused. Prints the step and BetterAuth's error and error_description
             as they came back, for example: consent: access_denied - This app belongs to another
             StoreFeeder account. A persona who needs MFA is reported as mfa_required. This is a result
             to record, not a crash.
          2  Bad arguments, unknown persona, no password for the persona, or an unreadable secret file.

        The password, client secret, session cookie and token are never printed (apart from the
        token going to --out).

        Personas and passwords come from {{PersonaDirectory.StoreDescription}}, which betterauth-session
        also reads. This is not the credential store behind get-sfclassic-service-token.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var parsed = ParsedArguments.Parse(args);
        if (parsed is ParsedArguments.Help)
        {
            Console.WriteLine(HelpText);
            return EXIT_SIGNED_IN;
        }
        if (parsed is ParsedArguments.Invalid invalid)
        {
            foreach (var problem in invalid.Problems)
                Console.Error.WriteLine($"Error: {problem}");
            Console.Error.WriteLine("Run 'gavin betterauth-sign-in help' for usage.");
            return EXIT_BAD_ARGUMENTS;
        }

        var arguments = ((ParsedArguments.Valid)parsed).Arguments;

        var lookup = PersonaDirectory.Find(_loadPersonas(), arguments.UserName, arguments.Email);
        if (lookup is not PersonaLookup.Found found)
            return BadArguments(((PersonaLookup.NotFound)lookup).Reason);
        var persona = found.Persona;
        if (string.IsNullOrEmpty(persona.Email))
            return BadArguments("No Email configured for this persona.");
        if (string.IsNullOrEmpty(persona.Password))
            return BadArguments($"No password configured for '{persona.Email}'. Add it to user secrets.");

        string secretContent;
        try
        {
            secretContent = await File.ReadAllTextAsync(arguments.ClientSecretFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return BadArguments($"Cannot read client_secret_file '{arguments.ClientSecretFile}': {exception.Message}");
        }

        var secretRead = ClientSecretRead.Parse(secretContent);
        if (secretRead is not ClientSecretRead.Read read)
            return BadArguments(((ClientSecretRead.Unreadable)secretRead).Reason);

        var clientId = arguments.ClientId ?? read.ClientId;
        if (clientId is null)
            return BadArguments("No client id: pass client_id= or use a secret file that carries clientId.");
        if (arguments.ClientId is not null && read.ClientId is not null && arguments.ClientId != read.ClientId)
            return BadArguments("client_id= does not match the clientId in the client secret file.");

        var request = new SignInRequest
        {
            Authority = arguments.Authority,
            Email = persona.Email,
            Password = persona.Password,
            ClientId = clientId,
            ClientSecret = read.Secret,
            RedirectUri = arguments.RedirectUri,
            Scope = arguments.Scope,
            Resource = arguments.Resource,
        };

        using var http = new HttpClient(_createHandler());
        var outcome = await new BetterAuthFlow(http).RunAsync(request);

        if (outcome is SignInOutcome.Refused refused)
        {
            Console.Error.WriteLine($"Refused at {refused.Step}: {Describe(refused)}");
            return EXIT_REFUSED;
        }

        var token = ((SignInOutcome.Succeeded)outcome).AccessToken;
        await File.WriteAllTextAsync(arguments.OutFile, token);
        Console.WriteLine($"Token written to {arguments.OutFile}");

        if (arguments.PrintClaims)
        {
            switch (JwtClaims.ReadPayload(token))
            {
                case ClaimsRead.Decoded decoded:
                    Console.WriteLine(decoded.Json);
                    break;
                case ClaimsRead.NotDecoded notDecoded:
                    Console.Error.WriteLine($"Warning: {notDecoded.Reason}");
                    break;
            }
        }

        return EXIT_SIGNED_IN;
    }

    private static string Describe(SignInOutcome.Refused refused) =>
        string.Join(" - ", new[] { refused.Error, refused.Description }.Where(s => !string.IsNullOrEmpty(s)));

    private static int BadArguments(string message)
    {
        Console.Error.WriteLine($"Error: {message}");
        return EXIT_BAD_ARGUMENTS;
    }
}
