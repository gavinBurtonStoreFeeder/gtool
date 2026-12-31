using System.ComponentModel;
using System.Text;
using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild.Tests;

public sealed class CountingProtector : IPasswordProtector
{
    public int UnprotectCalls { get; private set; }

    public void Reset() => UnprotectCalls = 0;

    public byte[] Protect(string password) => Encoding.UTF8.GetBytes(password).Reverse().ToArray();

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

    public List<ConsentRequest> ConsentRequests { get; } = [];

    public int IdentityPrompts { get; private set; }

    public void AskConsent(ConsentRequest request, CredentialStore store)
    {
        ConsentRequests.Add(request);

        if (ApproveConsent)
            store.Grant(request.Service, request.UserName, request.KeyHash, DateTime.UtcNow.AddHours(1));
    }

    public Task<bool> ConfirmIdentityAsync(string message)
    {
        IdentityPrompts++;
        return Task.FromResult(ConfirmIdentity);
    }

    public UsersOutcome EditUsers(CredentialStore store, UsersRequest? request) =>
        throw new InvalidOperationException("docker-build never opens the users window.");

    public void Toast(string title, string message) =>
        throw new InvalidOperationException("docker-build never raises a toast.");
}

public sealed class FakeCredentialWindow : IFeedCredentialDialog
{
    public bool Saves { get; set; } = true;

    public List<string> Opened { get; } = [];

    public bool EditSaved(CredentialStore store, string feed)
    {
        Opened.Add(feed);
        return Saves;
    }
}

public sealed class FakeLocator(DockerLocation location) : IDockerLocator
{
    public int Calls { get; private set; }

    public DockerLocation Locate()
    {
        Calls++;
        return location;
    }
}

public sealed class FakeDaemon(DaemonProbe answer) : IDockerDaemonProbe
{
    public List<string> Probed { get; } = [];

    public Task<DaemonProbe> ProbeAsync(string dockerExecutable)
    {
        Probed.Add(dockerExecutable);
        return Task.FromResult(answer);
    }
}

public sealed record RunnerCall(string Executable, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment);

public sealed class FakeRunner : IDockerRunner
{
    public int ExitCode { get; set; }

    public List<string> LinesToEmit { get; } = [];

    public Exception? Throws { get; set; }

    public List<RunnerCall> Calls { get; } = [];

    public Task<int> RunAsync(string dockerExecutable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine)
    {
        Calls.Add(new RunnerCall(dockerExecutable, [.. arguments], new Dictionary<string, string>(environment)));

        if (Throws is not null)
            throw Throws;

        foreach (var line in LinesToEmit)
            onLine(line);

        return Task.FromResult(ExitCode);
    }
}

public sealed class CountingReader(IFeedCredentialReader inner) : IFeedCredentialReader
{
    public int BuildReads { get; private set; }

    public StoredFeedCredential? Describe(string feed) => inner.Describe(feed);

    public FeedCredentialLookup ReadForBuild(string feed)
    {
        BuildReads++;
        return inner.ReadForBuild(feed);
    }
}

public sealed class Rig : IDisposable
{
    public const string FakeUser = "fake-feed-user-5521";
    public const string FakeToken = "ghp_FAKEtokenForTestsOnly0000000000000000";
    public const string DockerPath = @"C:\fake\docker.exe";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gavin-docker-build-tests-" + Guid.NewGuid().ToString("N"));

    public Rig(bool withCredential = true)
    {
        Directory.CreateDirectory(_folder);
        ContextFolder = Path.Combine(_folder, "service");
        Directory.CreateDirectory(ContextFolder);
        File.WriteAllText(Path.Combine(ContextFolder, "Dockerfile"), "FROM scratch");

        Store = new CredentialStore(Path.Combine(_folder, CredentialStore.FileName), Protector);

        if (withCredential)
            Store.SaveFeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, FakeUser, new PasswordChange.Set(FakeToken)));

        Protector.Reset();
        Reader = new CountingReader(new StoreFeedCredentialReader(Store));
        Consent = new TokenConsent(Store, Dialogs, () => DateTime.UtcNow, () => new Requester("agent.exe", ["agent.exe", "bash.exe"], "C:/work"));
    }

    public string Folder => _folder;

    public string ContextFolder { get; }

    public CountingProtector Protector { get; } = new();

    public CredentialStore Store { get; }

    public CountingReader Reader { get; }

    public FakeDialogs Dialogs { get; } = new();

    public FakeCredentialWindow CredentialWindow { get; } = new();

    public TokenConsent Consent { get; }

    public FakeLocator Locator { get; set; } = new(new DockerLocation.Found(DockerPath));

    public FakeDaemon Daemon { get; set; } = new(new DaemonProbe.Reachable("27.0.0"));

    public FakeRunner Runner { get; } = new();

    public StringWriter Output { get; } = new();

    public StringWriter Error { get; } = new();

    public DockerBuildCommand Command() => new(
        new DockerTools(Locator, Daemon, Runner),
        new FeedAccess(Store, Reader, Consent, Dialogs, CredentialWindow),
        new PathProbe(_folder, Directory.Exists, File.Exists),
        "HELP TEXT",
        Output,
        Error);

    public Task<int> RunAsync(params string[] args) => Command().RunAsync(args);

    public void AssertNoSecretAnywhere(params string[] alsoCheck)
    {
        var everything = new List<string> { Output.ToString(), Error.ToString() };
        everything.AddRange(Runner.Calls.SelectMany(call => call.Arguments));
        everything.AddRange(alsoCheck);

        foreach (var text in everything)
        {
            text.Should().NotContain(FakeToken);
            text.Should().NotContain(FakeUser);
            text.Should().NotContain(Uri.EscapeDataString(FakeToken));
            text.Should().NotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{FakeUser}:{FakeToken}")));
        }
    }

    public void AssertNothingBuilt()
    {
        Runner.Calls.Should().BeEmpty();
        Reader.BuildReads.Should().Be(0);
        Protector.UnprotectCalls.Should().Be(0);
    }

    public static Win32Exception StartFailure() => new(2, "The system cannot find the file specified.");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"docker-build tests could not delete {_folder}: {exception.Message}");
        }
    }
}
