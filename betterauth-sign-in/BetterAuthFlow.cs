using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Gavin.Plugins.BetterAuthSignIn;

public sealed class SignInRequest
{
    public required Uri Authority { get; init; }
    public required string Email { get; init; }
    public required string Password { get; init; }
    public required string ClientId { get; init; }
    public required string ClientSecret { get; init; }
    public required Uri RedirectUri { get; init; }
    public required string Scope { get; init; }
    public string? Resource { get; init; }

    public override string ToString() => $"SignInRequest({ClientId} at {Authority})";
}

public abstract record SignInOutcome
{
    public sealed record Succeeded(string AccessToken) : SignInOutcome
    {
        public override string ToString() => "Succeeded";
    }

    public sealed record Refused(string Step, string? Error, string? Description, bool MfaRequired = false) : SignInOutcome;
}

public sealed class BetterAuthFlow
{
    public const string SIGN_IN_STEP = "sign-in";
    public const string AUTHORISE_STEP = "authorise";
    public const string CONSENT_STEP = "consent";
    public const string STATE_STEP = "state check";
    public const string TOKEN_STEP = "token exchange";

    private readonly HttpClient _http;

    public BetterAuthFlow(HttpClient http)
    {
        _http = http;
    }

    public async Task<SignInOutcome> RunAsync(SignInRequest request)
    {
        var step = SIGN_IN_STEP;
        try
        {
            var authority = Normalise(request.Authority);

            var signedIn = await SignInAsync(request, authority);
            if (signedIn.Refusal is not null)
                return signedIn.Refusal;
            var cookie = signedIn.Cookie!;

            step = AUTHORISE_STEP;
            var pkce = Pkce.Generate();
            var state = Pkce.RandomState();
            var authorised = await AuthoriseAsync(request, authority, cookie, pkce, state);
            if (authorised.Refusal is not null)
                return authorised.Refusal;
            var redirect = authorised.Redirect!;

            if (redirect.Consent is not null)
            {
                step = CONSENT_STEP;
                var consented = await ConsentAsync(request, authority, cookie, redirect.Consent);
                if (consented.Refusal is not null)
                    return consented.Refusal;
                redirect = consented.Redirect!;
            }

            if (redirect.Parameters.State != state)
                return new SignInOutcome.Refused(STATE_STEP, "state_mismatch", "The state on the redirect is not the one this run sent.");

            step = TOKEN_STEP;
            return await ExchangeAsync(request, authority, redirect.Parameters.Code!, pkce);
        }
        catch (HttpRequestException exception)
        {
            return new SignInOutcome.Refused(step, "unreachable", exception.Message);
        }
        catch (TaskCanceledException exception) when (exception.InnerException is TimeoutException timeout)
        {
            return new SignInOutcome.Refused(step, "timeout", $"The identity provider did not answer within {_http.Timeout.TotalSeconds:0} seconds: {timeout.Message}");
        }
        catch (TaskCanceledException exception)
        {
            return new SignInOutcome.Refused(step, "cancelled", $"The request was cancelled: {exception.Message}");
        }
    }

    private async Task<(SignInOutcome.Refused? Refusal, string? Cookie)> SignInAsync(SignInRequest request, string authority)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{authority}/sign-in/email")
        {
            Content = Json(new { email = request.Email, password = request.Password }),
        };
        message.Headers.TryAddWithoutValidation("Origin", OriginOf(request.Authority));

        using var response = await _http.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();

        if (response.IsSuccessStatusCode && RedirectReader.IsTwoFactorChallenge(body))
            return (new SignInOutcome.Refused(SIGN_IN_STEP, "mfa_required", "This user needs a second factor, which this command cannot supply.", MfaRequired: true), null);

        if (!response.IsSuccessStatusCode)
            return (Refusal(SIGN_IN_STEP, response, body), null);

        var cookie = CookieHeader(response);
        return cookie.Length == 0
            ? (new SignInOutcome.Refused(SIGN_IN_STEP, "no_session", "Sign-in succeeded but set no session cookie."), null)
            : (null, cookie);
    }

    private async Task<(SignInOutcome.Refused? Refusal, RedirectStep? Redirect)> AuthoriseAsync(
        SignInRequest request, string authority, string cookie, PkcePair pkce, string state)
    {
        var query = new List<(string, string)>
        {
            ("response_type", "code"),
            ("client_id", request.ClientId),
            ("redirect_uri", request.RedirectUri.ToString()),
            ("scope", request.Scope),
            ("state", state),
            ("code_challenge", pkce.Challenge),
            ("code_challenge_method", "S256"),
        };
        if (request.Resource is not null)
            query.Add(("resource", request.Resource));

        using var message = new HttpRequestMessage(HttpMethod.Get, $"{authority}/oauth2/authorize?{FormEncode(query)}");
        message.Headers.TryAddWithoutValidation("Cookie", cookie);

        using var response = await _http.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();
        var location = response.Headers.Location?.ToString();
        var url = RedirectReader.ReadUrl(location, body, request.Authority);

        if (url is null)
            return (Refusal(AUTHORISE_STEP, response, body), null);

        return ClassifyRedirect(AUTHORISE_STEP, url, request.RedirectUri, allowConsent: true);
    }

    private async Task<(SignInOutcome.Refused? Refusal, RedirectStep? Redirect)> ConsentAsync(
        SignInRequest request, string authority, string cookie, string consentQuery)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{authority}/oauth2/consent")
        {
            Content = Json(new { accept = true, scope = request.Scope, oauth_query = consentQuery }),
        };
        message.Headers.TryAddWithoutValidation("Origin", OriginOf(request.Authority));
        message.Headers.TryAddWithoutValidation("Cookie", cookie);

        using var response = await _http.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return (Refusal(CONSENT_STEP, response, body), null);

        var url = RedirectReader.ReadUrl(response.Headers.Location?.ToString(), body, request.Authority);
        if (url is null)
            return (new SignInOutcome.Refused(CONSENT_STEP, "no_redirect", "Consent was accepted but the answer carried no redirect url."), null);

        return ClassifyRedirect(CONSENT_STEP, url, request.RedirectUri, allowConsent: false);
    }

    private async Task<SignInOutcome> ExchangeAsync(SignInRequest request, string authority, string code, PkcePair pkce)
    {
        var form = new List<(string, string)>
        {
            ("grant_type", "authorization_code"),
            ("code", code),
            ("redirect_uri", request.RedirectUri.ToString()),
            ("client_id", request.ClientId),
            ("client_secret", request.ClientSecret),
            ("code_verifier", pkce.Verifier),
        };
        if (request.Resource is not null)
            form.Add(("resource", request.Resource));

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{authority}/oauth2/token")
        {
            Content = new StringContent(FormEncode(form), Encoding.UTF8, "application/x-www-form-urlencoded"),
        };

        using var response = await _http.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return Refusal(TOKEN_STEP, response, body);

        var token = RedirectReader.ReadAccessToken(body);
        return token is null
            ? new SignInOutcome.Refused(TOKEN_STEP, "no_access_token", "The token response carried no access_token.")
            : new SignInOutcome.Succeeded(token);
    }

    private sealed record RedirectStep(string? Consent, RedirectParameters Parameters);

    private static (SignInOutcome.Refused? Refusal, RedirectStep? Redirect) ClassifyRedirect(string step, Uri url, Uri redirectUri, bool allowConsent)
    {
        var parameters = RedirectReader.ReadParameters(url);
        if (parameters.IsRefusal)
            return (new SignInOutcome.Refused(step, parameters.Error, parameters.ErrorDescription), null);

        if (parameters.Code is not null)
            return (null, new RedirectStep(null, parameters));

        if (allowConsent && url.AbsolutePath.Contains("consent", StringComparison.OrdinalIgnoreCase))
            return (null, new RedirectStep(url.Query.TrimStart('?'), parameters));

        var target = SameTarget(url, redirectUri) ? "the redirect uri without a code" : url.GetLeftPart(UriPartial.Path);
        return (new SignInOutcome.Refused(step, "unexpected_redirect", $"BetterAuth redirected to {target}."), null);
    }

    private static bool SameTarget(Uri a, Uri b) =>
        string.Equals(a.GetLeftPart(UriPartial.Path), b.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase);

    private static SignInOutcome.Refused Refusal(string step, HttpResponseMessage response, string body)
    {
        var error = RedirectReader.ReadError(body);
        return error.IsEstablished
            ? new SignInOutcome.Refused(step, error.Error, error.Description)
            : new SignInOutcome.Refused(step, $"http_{(int)response.StatusCode}", null);
    }

    private static string CookieHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values.Select(v => v.Split(';')[0]))
            : "";

    private static string Normalise(Uri authority) => authority.ToString().TrimEnd('/');

    private static string OriginOf(Uri authority) => authority.GetLeftPart(UriPartial.Authority);

    private static StringContent Json(object value) =>
        new(JsonSerializer.Serialize(value), new MediaTypeHeaderValue("application/json"));

    private static string FormEncode(IEnumerable<(string Key, string Value)> pairs) =>
        string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
}
