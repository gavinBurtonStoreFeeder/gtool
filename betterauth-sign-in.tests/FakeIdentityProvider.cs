using System.Net;
using System.Text;
using Gavin.Plugins.BetterAuthSignIn;

namespace Gavin.Plugins.BetterAuthSignIn.Tests;

public sealed record RecordedRequest(HttpMethod Method, string Path, string Query, string Body, IReadOnlyDictionary<string, string> Headers);

public sealed class FakeIdentityProvider : HttpMessageHandler
{
    public const string COOKIE = "session=abc123";
    public static readonly Uri RedirectUri = new("http://localhost:5999/callback");
    public static readonly Uri Authority = new("http://localhost:3000/api/auth");

    private readonly Dictionary<string, Func<RecordedRequest, HttpResponseMessage>> _routes = new();

    public List<RecordedRequest> Requests { get; } = new();

    public FakeIdentityProvider On(string path, Func<RecordedRequest, HttpResponseMessage> answer)
    {
        _routes[path] = answer;
        return this;
    }

    public RecordedRequest Single(string path) => Requests.Single(r => r.Path.EndsWith(path));

    public bool Received(string path) => Requests.Any(r => r.Path.EndsWith(path));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, body, headers);
        Requests.Add(recorded);

        var route = _routes.Keys.FirstOrDefault(k => recorded.Path.EndsWith(k));
        return route is null ? Json(HttpStatusCode.NotFound, "{\"error\":\"not_routed\"}") : _routes[route](recorded);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage SignedIn()
    {
        var response = Json(HttpStatusCode.OK, "{\"redirect\":false}");
        response.Headers.TryAddWithoutValidation("Set-Cookie", $"{COOKIE}; Path=/; HttpOnly");
        return response;
    }

    public static HttpResponseMessage UrlBody(string url) => Json(HttpStatusCode.OK, $"{{\"url\":\"{url}\",\"redirect\":true}}");

    public static HttpResponseMessage LocationHeader(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.TryAddWithoutValidation("Location", url);
        return response;
    }

    public static string StateOf(RecordedRequest authorise) => RedirectReader.ParseQuery(authorise.Query)["state"];

    public static string ConsentUrl => "http://localhost:3000/consent?client_id=app&scope=openid&sig=xyz";

    public FakeIdentityProvider WithSignIn() => On("/sign-in/email", _ => SignedIn());

    public FakeIdentityProvider WithTokenIssued(string token) =>
        On("/oauth2/token", _ => Json(HttpStatusCode.OK, $"{{\"access_token\":\"{token}\",\"token_type\":\"Bearer\"}}"));

    public FakeIdentityProvider WithAuthoriseRedirectingToCode(bool asLocationHeader) =>
        On("/oauth2/authorize", r =>
        {
            var url = $"{RedirectUri}?code=the-code&state={Uri.EscapeDataString(StateOf(r))}";
            return asLocationHeader ? LocationHeader(url) : UrlBody(url);
        });

    public FakeIdentityProvider WithAuthoriseRedirectingToConsent() =>
        On("/oauth2/authorize", _ => UrlBody(ConsentUrl));

    public FakeIdentityProvider WithConsentGranting() =>
        On("/oauth2/consent", _ =>
        {
            var authorise = Requests.Single(r => r.Path.EndsWith("/oauth2/authorize"));
            return UrlBody($"{RedirectUri}?code=the-code&state={Uri.EscapeDataString(StateOf(authorise))}");
        });

    public static SignInRequest Request(string? resource = "http://localhost:60448") => new()
    {
        Authority = Authority,
        Email = "kaaj@example.com",
        Password = "hunter2-password",
        ClientId = "app-client",
        ClientSecret = "very-secret-value",
        RedirectUri = RedirectUri,
        Scope = "openid profile email offline_access",
        Resource = resource,
    };

    public static async Task<SignInOutcome> Run(FakeIdentityProvider provider, SignInRequest? request = null)
    {
        using var http = new HttpClient(provider);
        return await new BetterAuthFlow(http).RunAsync(request ?? Request());
    }
}
