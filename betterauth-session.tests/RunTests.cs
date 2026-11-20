using System.Net;
using System.Text;
using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.BetterAuthSession.Tests;

public sealed class RunTests : IDisposable
{
    private const string Base = "http://localhost:3021";
    private const string Email = "kaaj@example.test";
    private const string Password = "pa55-word-never-printed";
    private const string CookieValue = "tok123.sig456";

    private static readonly DateTimeOffset Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("betterauth-session-tests-").FullName;
    private readonly FakeHandler _http = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    private string OutFile => Path.Combine(_dir, "cookie.txt");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private BetterAuthSessionPlugin Plugin(PersonaSet? personas = null) =>
        new(() => personas ?? PersonaSet.Loaded(new Dictionary<string, Persona>
            {
                ["kaaj-multi-admin"] = new(Email, Password),
                ["no-password"] = new("np@example.test", ""),
            }),
            _http, _out, _err, () => Now);

    private Task<int> Run(string user = "kaaj-multi-admin", string baseUrl = Base) =>
        Plugin().RunAsync([$"user={user}", $"base={baseUrl}", "--out", OutFile]);

    private void SignInSucceeds() => _http.Respond(BetterAuthSessionPlugin.SignInPath, _ =>
    {
        var response = Json(HttpStatusCode.OK, """{"redirect":false,"token":"tok123","user":{"email":"kaaj@example.test"}}""");
        response.Headers.Add("Set-Cookie", "better-auth.dont_remember=; Max-Age=0");
        response.Headers.Add("Set-Cookie", $"better-auth.session_token={CookieValue}; Max-Age=604800; Path=/; HttpOnly");
        return response;
    });

    private void GetSessionReturns(string body) =>
        _http.Respond(BetterAuthSessionPlugin.GetSessionPath, _ => Json(HttpStatusCode.OK, body));

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_good_sign_in_writes_only_the_cookie_and_prints_no_secrets()
    {
        SignInSucceeds();
        GetSessionReturns("""{"session":{"id":"s1"},"user":{"email":"KAAJ@example.test"}}""");

        var exit = await Run();

        exit.Should().Be(0, _err.ToString());
        File.ReadAllText(OutFile).Should().Be($"better-auth.session_token={CookieValue}");

        var stdout = _out.ToString();
        stdout.Should().Contain("Cookie: better-auth.session_token");
        stdout.Should().Contain("Expires: 2026-11-27 10:00:00 UTC");
        stdout.Should().Contain($"Written to: {OutFile}");
        (stdout + _err).Should().NotContain(CookieValue).And.NotContain(Password);
    }

    [Fact]
    public async Task Sign_in_posts_the_stored_credentials_with_an_origin_and_get_session_sends_the_cookie()
    {
        SignInSucceeds();
        GetSessionReturns("""{"user":{"email":"kaaj@example.test"}}""");

        await Run();

        _http.Requests.Should().HaveCount(2);
        var signIn = _http.Requests[0];
        signIn.Method.Should().Be(HttpMethod.Post);
        signIn.Url.Should().Be(Base + "/api/auth/sign-in/email");
        signIn.Origin.Should().Be(Base);
        signIn.Body.Should().Contain($"\"email\":\"{Email}\"").And.Contain($"\"password\":\"{Password}\"").And.Contain("\"rememberMe\":true");

        var getSession = _http.Requests[1];
        getSession.Method.Should().Be(HttpMethod.Get);
        getSession.Url.Should().Be(Base + "/api/auth/get-session");
        getSession.Cookie.Should().Be($"better-auth.session_token={CookieValue}");
    }

    [Fact]
    public async Task An_unknown_persona_names_the_stored_ones_and_makes_no_call()
    {
        var exit = await Run(user: "nobody");

        exit.Should().Be(1);
        _err.ToString().Should().Contain("No persona 'nobody'").And.Contain("kaaj-multi-admin, no-password");
        _http.Requests.Should().BeEmpty();
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task A_persona_with_no_password_makes_no_call()
    {
        var exit = await Run(user: "no-password");

        exit.Should().Be(1);
        _err.ToString().Should().Contain("has no password stored");
        _http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Personas_that_cannot_be_loaded_make_no_call()
    {
        var exit = await Plugin(PersonaSet.NotLoaded("Config section missing.")).RunAsync(["user=a", $"base={Base}", "--out", OutFile]);

        exit.Should().Be(1);
        _err.ToString().Should().Contain("Config section missing.");
        _http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Bad_arguments_make_no_call()
    {
        var exit = await Plugin().RunAsync(["user=kaaj-multi-admin"]);

        exit.Should().Be(1);
        _http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_sign_in_reports_betterauths_code_and_writes_nothing()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ =>
            Json(HttpStatusCode.Unauthorized, """{"code":"INVALID_EMAIL_OR_PASSWORD","message":"Invalid email or password"}"""));

        var exit = await Run();

        exit.Should().Be(1);
        _err.ToString().Should().Contain("HTTP 401 INVALID_EMAIL_OR_PASSWORD (Invalid email or password)");
        _err.ToString().Should().NotContain(Password);
        _http.Requests.Should().ContainSingle();
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task Mfa_required_says_how_to_get_past_it_locally()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ =>
            Json(HttpStatusCode.Forbidden, """{"code":"MFA_REQUIRED","message":"MFA verification required."}"""));

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain("MFA_REQUIRED").And.Contain("AUTH_SKIP_MFA=true");
    }

    [Fact]
    public async Task A_not_found_sign_in_points_at_the_base_url()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>nope</html>") });

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain("HTTP 404.").And.Contain("Check base=");
    }

    [Fact]
    public async Task An_unreachable_base_is_reported()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ => throw new HttpRequestException("No connection could be made"));

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain($"Could not reach {Base}: No connection could be made");
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task A_timeout_is_reported_as_unreachable()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ => throw new TaskCanceledException());

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain($"Could not reach {Base}: no response within");
    }

    [Fact]
    public async Task A_sign_in_with_no_session_cookie_writes_nothing()
    {
        _http.Respond(BetterAuthSessionPlugin.SignInPath, _ => Json(HttpStatusCode.OK, "{}"));

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain("set no cookie ending in session_token");
        _http.Requests.Should().ContainSingle();
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task A_cookie_get_session_does_not_recognise_writes_nothing()
    {
        SignInSucceeds();
        GetSessionReturns("null");

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain("returned no user");
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task A_cookie_for_someone_else_writes_nothing()
    {
        SignInSucceeds();
        GetSessionReturns("""{"user":{"email":"other@example.test"}}""");

        (await Run()).Should().Be(1);

        _err.ToString().Should().Contain("returned other@example.test, not kaaj@example.test");
        File.Exists(OutFile).Should().BeFalse();
    }

    [Fact]
    public async Task An_output_folder_that_does_not_exist_is_reported()
    {
        SignInSucceeds();
        GetSessionReturns("""{"user":{"email":"kaaj@example.test"}}""");
        var missing = Path.Combine(_dir, "missing", "cookie.txt");

        var exit = await Plugin().RunAsync(["user=kaaj-multi-admin", $"base={Base}", $"--out={missing}"]);

        exit.Should().Be(1);
        _err.ToString().Should().Contain($"Could not write {missing}");
        _err.ToString().Should().NotContain(CookieValue);
    }

    [Fact]
    public void Help_names_every_flag_and_where_the_output_goes()
    {
        var help = Plugin().HelpText;

        help.Should().Contain("user=").And.Contain("base=").And.Contain("--out").And.Contain("Output (stdout)");
        help.Should().NotContain("—");
    }

    private sealed record RecordedRequest(HttpMethod Method, string Url, string? Origin, string? Cookie, string Body);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

        public List<RecordedRequest> Requests { get; } = [];

        public void Respond(string path, Func<HttpRequestMessage, HttpResponseMessage> respond) => _responses[path] = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.TryGetValues("Origin", out var origin) ? origin.Single() : null,
                request.Headers.TryGetValues("Cookie", out var cookie) ? cookie.Single() : null,
                body));

            return _responses.TryGetValue(request.RequestUri.AbsolutePath, out var respond)
                ? respond(request)
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
