using System.Text;
using Gavin.Credentials;
using Gavin.Plugins.SfClassicTokens;

namespace Gavin.Plugins.SfClassicTokens.Tests;

public sealed class CountingProtector : IPasswordProtector
{
    public int ProtectCalls { get; private set; }

    public int UnprotectCalls { get; private set; }

    public void Reset()
    {
        ProtectCalls = 0;
        UnprotectCalls = 0;
    }

    public byte[] Protect(string password)
    {
        ProtectCalls++;
        return Encoding.UTF8.GetBytes(password).Reverse().ToArray();
    }

    public string Unprotect(byte[] protectedPassword)
    {
        UnprotectCalls++;
        return Encoding.UTF8.GetString(protectedPassword.Reverse().ToArray());
    }
}

public sealed class FakeDialogs : ICredentialDialogs
{
    public bool CanShowWindows { get; set; } = true;

    public bool ApproveConsent { get; set; } = true;

    public bool ConfirmIdentity { get; set; } = true;

    public bool UsersSaved { get; set; } = true;

    public TimeSpan GrantLength { get; set; } = TimeSpan.FromHours(1);

    public int ConsentWindows { get; private set; }

    public int IdentityPrompts { get; private set; }

    public int UsersWindows { get; private set; }

    public int WindowsOpened => ConsentWindows + UsersWindows;

    public List<ConsentRequest> ConsentRequests { get; } = [];

    public void AskConsent(ConsentRequest request, CredentialStore store)
    {
        ConsentWindows++;
        ConsentRequests.Add(request);

        if (ApproveConsent)
            store.Grant(request.Service, request.UserNames, request.KeyHash, DateTime.UtcNow.Add(GrantLength));
    }

    public Task<bool> ConfirmIdentityAsync(string message)
    {
        IdentityPrompts++;
        return Task.FromResult(ConfirmIdentity);
    }

    public UsersOutcome UsersResult { get; set; } = UsersOutcome.Saved;

    public Action<CredentialStore>? OnSendUsers { get; set; }

    public List<UsersRequest> UsersRequests { get; } = [];

    public List<string> Toasts { get; } = [];

    public UsersOutcome EditUsers(CredentialStore store, UsersRequest? request)
    {
        UsersWindows++;

        if (request is null)
            return UsersSaved ? UsersOutcome.Saved : UsersOutcome.Closed;

        UsersRequests.Add(request);

        if (UsersResult == UsersOutcome.SavedAndSend)
            OnSendUsers?.Invoke(store);

        return UsersResult;
    }

    public void Toast(string title, string message) => Toasts.Add(message);
}

public sealed class RecordingHandler(HttpStatusCode status = HttpStatusCode.OK, string body = """{"access_token":"tok-123"}""") : HttpMessageHandler
{
    public List<(Uri? Url, Dictionary<string, string> Form)> Requests { get; } = [];

    public Func<Dictionary<string, string>, (HttpStatusCode Status, string Body)>? Respond { get; set; }

    public void TokenPerUsername(string? failFor = null) =>
        Respond = form => form["username"] == failFor
            ? (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
            : (HttpStatusCode.OK, $$"""{"access_token":"tok-{{form["username"].Split('@')[0]}}"}""");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);

        var form = text.Length == 0
            ? new Dictionary<string, string>()
            : text.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

        Requests.Add((request.RequestUri, form));

        if (Respond is not null)
        {
            var (chosenStatus, chosenBody) = Respond(form);
            return new HttpResponseMessage(chosenStatus) { Content = new StringContent(chosenBody) };
        }

        return new HttpResponseMessage(status) { Content = new StringContent(body) };
    }
}

public sealed class Rig : IDisposable
{
    public const string ServicePassword = "service-secret-pw";
    public const string RestPassword = "rest-secret-pw";
    public const string AccountGuid = "11111111-2222-3333-4444-555555555555";
    public const string InternalGuid = "99999999-2222-3333-4444-555555555555";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gavin-token-tests-" + Guid.NewGuid().ToString("N"));

    public Rig(HttpStatusCode status = HttpStatusCode.OK)
    {
        Directory.CreateDirectory(_folder);
        Protector = new CountingProtector();
        Store = new CredentialStore(Path.Combine(_folder, CredentialStore.FileName), Protector);
        Handler = new RecordingHandler(status);
        Http = new HttpClient(Handler);
        Consent = new TokenConsent(Store, Dialogs, () => DateTime.UtcNow, () => new Requester("test.exe", ["test.exe"], "C:/work"));

        Store.ReplaceUsers(
        [
            new UserEdit(CredentialService.Service, "alice", "alice@example.com", null, null, new PasswordChange.Set(ServicePassword)),
            new UserEdit(CredentialService.Rest, "alice", "alice.rest@example.com", AccountGuid, null, new PasswordChange.Set(RestPassword)),
            new UserEdit(CredentialService.Rest, "staff", "staff@example.com", AccountGuid, InternalGuid, new PasswordChange.Set(RestPassword)),
        ]);

        Protector.Reset();
    }

    public CountingProtector Protector { get; }

    public CredentialStore Store { get; }

    public FakeDialogs Dialogs { get; } = new();

    public RecordingHandler Handler { get; }

    public HttpClient Http { get; }

    public TokenConsent Consent { get; }

    public StringWriter Output { get; } = new();

    public StringWriter Error { get; } = new();

    public SfClassicServiceAdapterOptions ServiceOptions { get; } = new()
    {
        TokenEndpoint = "https://auth.example.com/connect/token",
        ClientId = "sf.web.c",
        Scopes = "sf.web.api sf.user",
        Environments = new Dictionary<string, string>
        {
            ["local"] = "http://localhost:5000/connect/token",
            ["dev"] = "https://auth.example.com/connect/token",
        },
    };

    public SfClassicRestApiOptions RestOptions { get; } = new()
    {
        TokenEndpoint = "http://localhost/Rest/Token",
        Environments = new Dictionary<string, string> { ["dev"] = "https://rest-dev.example.com/Token" },
    };

    public ServiceTokenCommand ServiceCommand(SettingsLoad<SfClassicServiceAdapterOptions>? settings = null) =>
        new(Store, Dialogs, Consent, Http, settings ?? new SettingsLoad<SfClassicServiceAdapterOptions>.Loaded(ServiceOptions), "HELP", Output, Error);

    public RestTokenCommand RestCommand(SettingsLoad<SfClassicRestApiOptions>? settings = null) =>
        new(Store, Dialogs, Consent, Http, settings ?? new SettingsLoad<SfClassicRestApiOptions>.Loaded(RestOptions), "HELP", Output, Error);

    public void AddUser(CredentialService service, string name, string email, string? accountGuid = null)
    {
        Store.ReplaceUsers(
        [
            .. Store.AllUsers().Select(u => new UserEdit(u.Service, u.Name, u.Email, u.AccountGuid, u.InternalUserAccountGuid, new PasswordChange.Keep(u.Name))),
            new UserEdit(service, name, email, accountGuid, null, new PasswordChange.Set(name + "-pw")),
        ]);
        Protector.Reset();
    }

    public string PrintedGrantKey() => Error.ToString().Split("grant=")[1].Split(' ')[0];

    public void AssertNothingHappened()
    {
        Handler.Requests.Should().BeEmpty();
        Protector.UnprotectCalls.Should().Be(0);
    }

    public void Dispose()
    {
        Http.Dispose();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
