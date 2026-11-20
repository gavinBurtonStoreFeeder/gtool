using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.BetterAuthSession;

public sealed class BetterAuthSessionPlugin : IGavinPlugin
{
    public const string SignInPath = SessionRequest.AuthPath + "/sign-in/email";
    public const string GetSessionPath = SessionRequest.AuthPath + "/get-session";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<PersonaSet> _loadPersonas;
    private readonly HttpMessageHandler _handler;
    private readonly TextWriter _out;
    private readonly TextWriter _err;
    private readonly Func<DateTimeOffset> _now;

    public BetterAuthSessionPlugin()
        : this(PersonaStore.LoadFromUserSecrets,
            new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false },
            Console.Out,
            Console.Error,
            () => DateTimeOffset.UtcNow)
    {
    }

    public BetterAuthSessionPlugin(Func<PersonaSet> loadPersonas, HttpMessageHandler handler, TextWriter output, TextWriter error, Func<DateTimeOffset> now)
    {
        _loadPersonas = loadPersonas;
        _handler = handler;
        _out = output;
        _err = error;
        _now = now;
    }

    public string Command => "betterauth-session";
    public string Description => "Sign a stored persona in at BetterAuth and write its session cookie to a file";

    public string HelpText => $$"""
        Usage:
          gavin betterauth-session user=<persona> base=<BetterAuth base url> --out <file>
          gavin betterauth-session help

        Signs the persona in at BetterAuth with its stored password and writes the
        session cookie to a file, so an agent gets a signed-in browser session
        without ever seeing the password.

        user=    The persona, the same names as 'gavin get-sfclassic-service-token list'
                 (e.g. kaaj-multi-admin). Read from user secrets {{PersonaStore.UserSecretsId}},
                 section {{PersonaStore.UsersSection}}.
        base=    The BetterAuth origin, without {{SessionRequest.AuthPath}}, e.g.
                 http://localhost:3021 locally or https://login-dev.storefeeder.com on dev.
        --out    The file the cookie is written to, as one line of name=value, ready for
                 a Cookie: header. Also accepted as --out=<file>. Required: the cookie is
                 never printed. An existing file is overwritten; its folder must exist.

        What it does:
          1. POST <base>{{SignInPath}} with the persona's email and password,
             rememberMe true, and Origin set to <base>.
          2. Takes the Set-Cookie whose name ends in {{SessionCookie.SessionTokenSuffix}}
             (better-auth.session_token, or __Secure-better-auth.session_token on https).
          3. GET <base>{{GetSessionPath}} with that cookie, and checks it returns the
             persona's own user before anything is written.
          4. Writes the cookie to --out.

        Output (stdout): the persona, the cookie name, its expiry and the output path.
        The cookie value and the password are never printed.

        Exit codes: 0 when the file is written, 1 on any failure, with the reason on
        stderr: bad arguments, an unknown persona, a persona with no stored password,
        an unreachable base url, a refused sign-in (with BetterAuth's error code),
        no session cookie in the response, or get-session not returning the persona.

        Gotchas:
          - A persona that needs MFA is refused with MFA_REQUIRED. A local BetterAuth
            started with AUTH_SKIP_MFA=true signs it in without the challenge.
          - Requests time out after {{RequestTimeout.TotalSeconds}} seconds.

        Using the cookie:
          curl -H "Cookie: $(cat <file>)" <base>{{GetSessionPath}}
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var request = SessionRequest.Parse(args);
        if (request.Kind == SessionRequestKind.ShowHelp)
        {
            _out.WriteLine(HelpText);
            return 0;
        }

        if (request.Kind == SessionRequestKind.Rejected)
        {
            foreach (var problem in request.Problems)
                _err.WriteLine($"Error: {problem}");
            _err.WriteLine("Run 'gavin betterauth-session help' for usage.");
            return 1;
        }

        var personas = _loadPersonas();
        if (!personas.IsLoaded)
            return Fail(personas.LoadProblem);

        if (!personas.Personas.TryGetValue(request.User, out var persona))
            return Fail($"No persona '{request.User}'. Stored personas: {string.Join(", ", personas.Personas.Keys.Order(StringComparer.OrdinalIgnoreCase))}.");

        if (string.IsNullOrEmpty(persona.Email))
            return Fail($"Persona '{request.User}' has no Email stored.");

        if (string.IsNullOrEmpty(persona.Password))
            return Fail($"Persona '{request.User}' has no password stored. Ask Gavin to add it to user secrets.");

        using var http = new HttpClient(_handler, disposeHandler: false) { Timeout = RequestTimeout };

        var signIn = await SignInAsync(http, request, persona);
        if (!signIn.IsFound)
            return 1;

        var verified = await VerifyAsync(http, request, persona, signIn);
        if (!verified)
            return 1;

        try
        {
            await File.WriteAllTextAsync(request.OutPath, signIn.CookieHeader);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail($"Could not write {request.OutPath}: {ex.Message}");
        }

        _out.WriteLine($"Done: signed in as {request.User} ({persona.Email}) at {request.BaseUrl}");
        _out.WriteLine($"Cookie: {signIn.Name}");
        _out.WriteLine($"Expires: {signIn.ExpiryText}");
        _out.WriteLine($"Written to: {Path.GetFullPath(request.OutPath)}");
        return 0;
    }

    private async Task<SessionCookie> SignInAsync(HttpClient http, SessionRequest request, Persona persona)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, request.BaseUrl + SignInPath)
        {
            Content = JsonContent.Create(new { email = persona.Email, password = persona.Password, rememberMe = true }),
        };
        message.Headers.Add("Origin", new Uri(request.BaseUrl).GetLeftPart(UriPartial.Authority));

        var response = await SendAsync(http, message, request.BaseUrl);
        if (response is null)
            return SessionCookie.NotFound;

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorAsync(response);
                var hint = error.Code switch
                {
                    "MFA_REQUIRED" => " This persona needs MFA here; a local BetterAuth started with AUTH_SKIP_MFA=true skips it.",
                    "MFA_NOT_SET_UP" => " This persona has MFA turned on but not set up; use a local BetterAuth started with AUTH_SKIP_MFA=true.",
                    _ when response.StatusCode == HttpStatusCode.NotFound => $" Check base= is the BetterAuth origin; {SignInPath} was not found under it.",
                    _ => "",
                };
                Fail($"Sign-in refused for '{request.User}' at {request.BaseUrl}: HTTP {(int)response.StatusCode}{error.Describe()}.{hint}");
                return SessionCookie.NotFound;
            }

            var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
            var cookie = SessionCookie.FromSetCookieHeaders(setCookies, _now());
            if (!cookie.IsFound)
                Fail($"Sign-in for '{request.User}' returned HTTP {(int)response.StatusCode} but set no cookie ending in {SessionCookie.SessionTokenSuffix}.");

            return cookie;
        }
    }

    private async Task<bool> VerifyAsync(HttpClient http, SessionRequest request, Persona persona, SessionCookie cookie)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, request.BaseUrl + GetSessionPath);
        message.Headers.Add("Cookie", cookie.CookieHeader);

        var response = await SendAsync(http, message, request.BaseUrl);
        if (response is null)
            return false;

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                Fail($"The new cookie was refused by {GetSessionPath}: HTTP {(int)response.StatusCode}. Nothing was written.");
                return false;
            }

            var email = ReadSessionEmail(await response.Content.ReadAsStringAsync());
            if (!string.Equals(email, persona.Email, StringComparison.OrdinalIgnoreCase))
            {
                Fail(email.Length == 0
                    ? $"{GetSessionPath} returned no user for the new cookie. Nothing was written."
                    : $"{GetSessionPath} returned {email}, not {persona.Email}. Nothing was written.");
                return false;
            }

            return true;
        }
    }

    private async Task<HttpResponseMessage?> SendAsync(HttpClient http, HttpRequestMessage message, string baseUrl)
    {
        try
        {
            return await http.SendAsync(message);
        }
        catch (HttpRequestException ex)
        {
            Fail($"Could not reach {baseUrl}: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            Fail($"Could not reach {baseUrl}: no response within {RequestTimeout.TotalSeconds} seconds.");
        }

        return null;
    }

    private static string ReadSessionEmail(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("user", out var user)
                && user.ValueKind == JsonValueKind.Object
                && user.TryGetProperty("email", out var email)
                && email.ValueKind == JsonValueKind.String
                ? email.GetString()!
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static async Task<BetterAuthError> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return BetterAuthError.Unreadable;

            var code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "";
            var text = doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "";
            return new BetterAuthError(code, text);
        }
        catch (JsonException)
        {
            return BetterAuthError.Unreadable;
        }
    }

    private int Fail(string message)
    {
        _err.WriteLine($"Error: {message}");
        return 1;
    }
}

public sealed record BetterAuthError(string Code, string Message)
{
    public static readonly BetterAuthError Unreadable = new("", "");

    public string Describe() => (Code.Length, Message.Length) switch
    {
        (0, 0) => "",
        (_, 0) => $" {Code}",
        (0, _) => $" ({Message})",
        _ => $" {Code} ({Message})",
    };
}
