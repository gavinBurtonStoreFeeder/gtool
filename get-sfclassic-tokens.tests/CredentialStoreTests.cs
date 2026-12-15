using System.Text;
using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens.Tests;

public sealed class PasswordProtectorTests
{
    [Fact]
    public void RoundTripsAPasswordAndDoesNotStoreItInTheClear()
    {
        var protector = new PasswordProtector();

        var bytes = protector.Protect("hunter2-plain");

        Encoding.UTF8.GetString(bytes).Should().NotContain("hunter2-plain");
        protector.Unprotect(bytes).Should().Be("hunter2-plain");
    }

    [Fact]
    public void ProtectingTheSamePasswordTwiceGivesDifferentBytes()
    {
        var protector = new PasswordProtector();

        protector.Protect("same").Should().NotEqual(protector.Protect("same"));
    }
}

public sealed class CredentialStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gavin-store-tests-" + Guid.NewGuid().ToString("N"));
    private readonly CountingProtector _protector = new();
    private readonly CredentialStore _store;

    public CredentialStoreTests()
    {
        _store = new CredentialStore(Path.Combine(_folder, CredentialStore.FileName), _protector);
    }

    private static UserEdit ServiceUser(string name, PasswordChange password, string email = "a@example.com") =>
        new(CredentialService.Service, name, email, null, null, password);

    [Fact]
    public void DefaultPathIsUnderTheGavinFolderInAppData()
    {
        CredentialStore.DefaultPath.Should().EndWith(Path.Combine("StoreFeeder", "gavin", "credentials.db"));
    }

    [Fact]
    public void StoredPasswordIsNeverWrittenToTheDatabaseFileInTheClear()
    {
        var real = new CredentialStore(Path.Combine(_folder, "real.db"), new PasswordProtector());

        real.ReplaceUsers([ServiceUser("alice", new PasswordChange.Set("plain-text-marker-9731"))]);

        var contents = Encoding.Latin1.GetString(File.ReadAllBytes(real.DatabasePath));
        contents.Should().NotContain("plain-text-marker-9731");
        real.PasswordForTokenRequest(CredentialService.Service, "alice").Should().Be(new PasswordLookup.Found("plain-text-marker-9731"));
    }

    [Fact]
    public void ABlankPasswordKeepsTheStoredOneWithoutReEncryptingOrDecrypting()
    {
        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Set("first"))]);
        var protectCalls = _protector.ProtectCalls;

        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Keep("alice"), "changed@example.com")]);

        _protector.ProtectCalls.Should().Be(protectCalls);
        _protector.UnprotectCalls.Should().Be(0);
        _store.Users(CredentialService.Service).Single().Email.Should().Be("changed@example.com");
        _store.PasswordForTokenRequest(CredentialService.Service, "alice").Should().Be(new PasswordLookup.Found("first"));
    }

    [Fact]
    public void ANewPasswordReplacesTheStoredOne()
    {
        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Set("first"))]);

        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Set("second"))]);

        _store.PasswordForTokenRequest(CredentialService.Service, "alice").Should().Be(new PasswordLookup.Found("second"));
    }

    [Fact]
    public void KeepingAPasswordThatWasNeverStoredIsRefused()
    {
        var act = () => _store.ReplaceUsers([ServiceUser("ghost", new PasswordChange.Keep("ghost"))]);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ARemovedUserIsGone()
    {
        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Set("a")), ServiceUser("bob", new PasswordChange.Set("b"))]);

        _store.ReplaceUsers([ServiceUser("alice", new PasswordChange.Keep("alice"))]);

        _store.Users(CredentialService.Service).Select(user => user.Name).Should().Equal("alice");
        _store.PasswordForTokenRequest(CredentialService.Service, "bob").Should().Be(new PasswordLookup.NotStored());
    }

    [Fact]
    public void RestUsersKeepTheirGuidsAndStayApartFromServiceUsers()
    {
        _store.ReplaceUsers(
        [
            ServiceUser("alice", new PasswordChange.Set("s")),
            new UserEdit(CredentialService.Rest, "alice", "r@example.com", Rig.AccountGuid, Rig.InternalGuid, new PasswordChange.Set("r")),
        ]);

        var rest = _store.Users(CredentialService.Rest).Single();
        rest.AccountGuid.Should().Be(Rig.AccountGuid);
        rest.InternalUserAccountGuid.Should().Be(Rig.InternalGuid);
        _store.Users(CredentialService.Service).Single().Email.Should().Be("a@example.com");
        _store.PasswordForTokenRequest(CredentialService.Rest, "alice").Should().Be(new PasswordLookup.Found("r"));
        _store.PasswordForTokenRequest(CredentialService.Service, "alice").Should().Be(new PasswordLookup.Found("s"));
    }

    [Fact]
    public void AGrantKeyIsStoredAsAHashOnly()
    {
        var key = GrantKeys.New();
        _store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(key), DateTime.UtcNow.AddHours(1));

        Encoding.Latin1.GetString(File.ReadAllBytes(_store.DatabasePath)).Should().NotContain(key);
    }

    [Fact]
    public void AGrantWorksOnlyForItsOwnUserAndService()
    {
        var key = GrantKeys.New();
        var now = DateTime.UtcNow;
        _store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(key), now.AddHours(1));

        _store.ActiveGrant(CredentialService.Service, "alice", key, now).Should().NotBeNull();
        _store.ActiveGrant(CredentialService.Service, "bob", key, now).Should().BeNull();
        _store.ActiveGrant(CredentialService.Rest, "alice", key, now).Should().BeNull();
    }

    [Fact]
    public void OneKeyCanBeStoredForSeveralUsersOfTheSameService()
    {
        var key = GrantKeys.New();
        var now = DateTime.UtcNow;
        _store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(key), now.AddHours(1));
        _store.Grant(CredentialService.Service, "bob", GrantKeys.Hash(key), now.AddHours(1));

        _store.ActiveGrant(CredentialService.Service, "alice", key, now).Should().NotBeNull();
        _store.ActiveGrant(CredentialService.Service, "bob", key, now).Should().NotBeNull();
        _store.ActiveGrant(CredentialService.Service, "carol", key, now).Should().BeNull();
        _store.ActiveGrant(CredentialService.Rest, "alice", key, now).Should().BeNull();
    }

    [Fact]
    public void ADatabaseKeyedOnTheHashAloneIsMigratedAndKeepsItsGrants()
    {
        var key = GrantKeys.New();
        var expires = DateTime.UtcNow.AddHours(1);
        Directory.CreateDirectory(_folder);

        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE UserGrants (KeyHash TEXT NOT NULL PRIMARY KEY, Service TEXT NOT NULL, UserName TEXT NOT NULL COLLATE NOCASE, ExpiresUtc TEXT NOT NULL);
                INSERT INTO UserGrants VALUES ($hash, $service, 'alice', $expires);
                """;
            command.Parameters.AddWithValue("$hash", GrantKeys.Hash(key));
            command.Parameters.AddWithValue("$service", CredentialService.Service.Key());
            command.Parameters.AddWithValue("$expires", expires.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }

        _store.Grant(CredentialService.Service, "bob", GrantKeys.Hash(key), expires);

        _store.ActiveGrant(CredentialService.Service, "alice", key, DateTime.UtcNow).Should().NotBeNull();
        _store.ActiveGrant(CredentialService.Service, "bob", key, DateTime.UtcNow).Should().NotBeNull();
    }

    [Fact]
    public void AGrantStopsWorkingAtItsExpiry()
    {
        var key = GrantKeys.New();
        var now = DateTime.UtcNow;
        _store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(key), now.AddMinutes(10));

        _store.ActiveGrant(CredentialService.Service, "alice", key, now.AddMinutes(9)).Should().NotBeNull();
        _store.ActiveGrant(CredentialService.Service, "alice", key, now.AddMinutes(11)).Should().BeNull();
        _store.ActiveGrants(now.AddMinutes(11)).Should().BeEmpty();
    }

    [Fact]
    public void RevokingEndsTheGrantForThatUserAndServiceOnly()
    {
        var now = DateTime.UtcNow;
        var serviceKey = GrantKeys.New();
        var restKey = GrantKeys.New();
        _store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(serviceKey), now.AddHours(1));
        _store.Grant(CredentialService.Rest, "alice", GrantKeys.Hash(restKey), now.AddHours(1));

        _store.Revoke(CredentialService.Service, "alice").Should().BeTrue();

        _store.ActiveGrant(CredentialService.Service, "alice", serviceKey, now).Should().BeNull();
        _store.ActiveGrant(CredentialService.Rest, "alice", restKey, now).Should().NotBeNull();
    }

    [Fact]
    public void GrantKeyHashIgnoresCaseAndSurroundingSpace()
    {
        GrantKeys.Hash(" ABC-def ").Should().Be(GrantKeys.Hash("abc-DEF"));
    }

    [Fact]
    public void AMissingDatabaseReadsAsEmptyAndIsNotCreatedByReading()
    {
        _store.Users(CredentialService.Service).Should().BeEmpty();
        _store.ActiveGrants(DateTime.UtcNow).Should().BeEmpty();
        _store.Exists.Should().BeFalse();
    }

    [Fact]
    public void ValidationCollectsEveryProblem()
    {
        var problems = CredentialValidation.Users(
        [
            new UserEdit(CredentialService.Rest, "bad name", "not-an-email", "not-a-guid", "also-bad", new PasswordChange.NotGiven()),
            ServiceUser("dup", new PasswordChange.Set("x")),
            ServiceUser("DUP", new PasswordChange.Set("x")),
        ]);

        problems.Select(problem => problem.Field).Should().Contain(
        [
            "users[0].name", "users[0].email", "users[0].password", "users[0].accountGuid", "users[0].internalUserAccountGuid", "users[2].name",
        ]);
    }

    [Fact]
    public void TheSameNameOnBothServicesIsNotADuplicate()
    {
        CredentialValidation.Users(
        [
            ServiceUser("alice", new PasswordChange.Set("x")),
            new UserEdit(CredentialService.Rest, "alice", "a@example.com", Rig.AccountGuid, null, new PasswordChange.Set("x")),
        ]).Should().BeEmpty();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
