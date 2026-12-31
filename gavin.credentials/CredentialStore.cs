using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Gavin.Credentials;

public sealed class CredentialStore(string databasePath, IPasswordProtector protector)
{
    public const string FileName = "credentials.db";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS ServiceUsers (
            Name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
            Email TEXT NOT NULL,
            ProtectedPassword BLOB NOT NULL
        );
        CREATE TABLE IF NOT EXISTS RestUsers (
            Name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
            Email TEXT NOT NULL,
            ProtectedPassword BLOB NOT NULL,
            AccountGuid TEXT NOT NULL,
            InternalUserAccountGuid TEXT NULL
        );
        CREATE TABLE IF NOT EXISTS UserGrants (
            KeyHash TEXT NOT NULL PRIMARY KEY,
            Service TEXT NOT NULL,
            UserName TEXT NOT NULL COLLATE NOCASE,
            ExpiresUtc TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS FeedCredentials (
            Feed TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
            UserName TEXT NOT NULL,
            ProtectedToken BLOB NOT NULL
        );
        """;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StoreFeeder", "gavin", FileName);

    public static CredentialStore OpenDefault() => new(DefaultPath, new PasswordProtector());

    public string DatabasePath { get; } = databasePath;

    public bool Exists => File.Exists(DatabasePath);

    public string DisplayPath
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            return appData.Length > 0 && DatabasePath.StartsWith(appData, StringComparison.OrdinalIgnoreCase)
                ? "%APPDATA%" + DatabasePath[appData.Length..]
                : DatabasePath;
        }
    }

    public IReadOnlyList<StoredUser> Users(CredentialService service)
    {
        if (!Exists || service == CredentialService.NuGetFeed)
            return [];

        using var connection = Connect();
        using var command = connection.CreateCommand();

        command.CommandText = service == CredentialService.Rest
            ? "SELECT Name, Email, AccountGuid, InternalUserAccountGuid FROM RestUsers ORDER BY Name"
            : "SELECT Name, Email FROM ServiceUsers ORDER BY Name";

        var users = new List<StoredUser>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            users.Add(service == CredentialService.Rest
                ? new StoredUser(service, reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3))
                : new StoredUser(service, reader.GetString(0), reader.GetString(1), null, null));
        }

        return users;
    }

    public IReadOnlyList<StoredUser> AllUsers() =>
        [.. Users(CredentialService.Service), .. Users(CredentialService.Rest)];

    public PasswordLookup PasswordForTokenRequest(CredentialService service, string name)
    {
        if (!Exists)
            return new PasswordLookup.NotStored();

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT ProtectedPassword FROM {Table(service)} WHERE Name = $name";
        command.Parameters.AddWithValue("$name", name);

        return command.ExecuteScalar() is byte[] protectedPassword
            ? new PasswordLookup.Found(protector.Unprotect(protectedPassword))
            : new PasswordLookup.NotStored();
    }

    public void ReplaceUsers(IReadOnlyList<UserEdit> users)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();

        var stored = new Dictionary<CredentialService, Dictionary<string, byte[]>>
        {
            [CredentialService.Service] = ProtectedPasswords(connection, transaction, CredentialService.Service),
            [CredentialService.Rest] = ProtectedPasswords(connection, transaction, CredentialService.Rest),
        };

        Execute(connection, transaction, "DELETE FROM ServiceUsers");
        Execute(connection, transaction, "DELETE FROM RestUsers");

        foreach (var user in users)
            UpsertUser(connection, transaction, user, stored[user.Service]);

        transaction.Commit();
    }

    public TokenGrant? ActiveGrant(CredentialService service, string userName, string grantKey, DateTime nowUtc)
    {
        if (!Exists)
            return null;

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ExpiresUtc FROM UserGrants WHERE KeyHash = $hash AND Service = $service AND UserName = $user";
        command.Parameters.AddWithValue("$hash", GrantKeys.Hash(grantKey));
        command.Parameters.AddWithValue("$service", service.Key());
        command.Parameters.AddWithValue("$user", userName);

        if (command.ExecuteScalar() is not string expiresText)
            return null;

        var expires = ParseUtc(expiresText);
        return expires > nowUtc ? new TokenGrant(service, userName, expires) : null;
    }

    public IReadOnlyList<TokenGrant> ActiveGrants(DateTime nowUtc)
    {
        if (!Exists)
            return [];

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Service, UserName, ExpiresUtc FROM UserGrants ORDER BY Service, UserName, ExpiresUtc";

        var grants = new List<TokenGrant>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var expires = ParseUtc(reader.GetString(2));

            if (expires > nowUtc && CredentialServices.FromKey(reader.GetString(0)) is { } service)
                grants.Add(new TokenGrant(service, reader.GetString(1), expires));
        }

        return grants;
    }

    public void Grant(CredentialService service, string userName, string keyHash, DateTime expiresUtc)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO UserGrants (KeyHash, Service, UserName, ExpiresUtc) VALUES ($hash, $service, $user, $expires)";
        command.Parameters.AddWithValue("$hash", keyHash);
        command.Parameters.AddWithValue("$service", service.Key());
        command.Parameters.AddWithValue("$user", userName);
        command.Parameters.AddWithValue("$expires", expiresUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public bool Revoke(CredentialService service, string userName)
    {
        if (!Exists)
            return false;

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM UserGrants WHERE Service = $service AND UserName = $user";
        command.Parameters.AddWithValue("$service", service.Key());
        command.Parameters.AddWithValue("$user", userName);
        return command.ExecuteNonQuery() > 0;
    }

    public StoredFeedCredential? FeedCredential(string feed)
    {
        if (!Exists)
            return null;

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Feed, UserName FROM FeedCredentials WHERE Feed = $feed";
        command.Parameters.AddWithValue("$feed", feed);

        using var reader = command.ExecuteReader();
        return reader.Read() ? new StoredFeedCredential(reader.GetString(0), reader.GetString(1)) : null;
    }

    public FeedCredentialLookup FeedCredentialForBuild(string feed)
    {
        if (!Exists)
            return new FeedCredentialLookup.NotStored();

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT UserName, ProtectedToken FROM FeedCredentials WHERE Feed = $feed";
        command.Parameters.AddWithValue("$feed", feed);

        using var reader = command.ExecuteReader();

        return reader.Read()
            ? new FeedCredentialLookup.Found(reader.GetString(0), protector.Unprotect((byte[])reader[1]))
            : new FeedCredentialLookup.NotStored();
    }

    public void SaveFeedCredential(FeedCredentialEdit edit)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();

        byte[] protectedToken;

        if (edit.Token is PasswordChange.Set { Value.Length: > 0 } set)
        {
            protectedToken = protector.Protect(set.Value);
        }
        else
        {
            using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT ProtectedToken FROM FeedCredentials WHERE Feed = $feed";
            read.Parameters.AddWithValue("$feed", edit.Feed);

            protectedToken = read.ExecuteScalar() as byte[]
                ?? throw new InvalidOperationException($"There is no saved token for {edit.Feed} to keep.");
        }

        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = """
            INSERT INTO FeedCredentials (Feed, UserName, ProtectedToken) VALUES ($feed, $user, $token)
            ON CONFLICT(Feed) DO UPDATE SET UserName = excluded.UserName, ProtectedToken = excluded.ProtectedToken
            """;
        write.Parameters.AddWithValue("$feed", edit.Feed);
        write.Parameters.AddWithValue("$user", edit.UserName.Trim());
        write.Parameters.AddWithValue("$token", protectedToken);
        write.ExecuteNonQuery();

        transaction.Commit();
    }

    public bool RemoveFeedCredential(string feed)
    {
        if (!Exists)
            return false;

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM FeedCredentials WHERE Feed = $feed";
        command.Parameters.AddWithValue("$feed", feed);
        return command.ExecuteNonQuery() > 0;
    }

    private static string Table(CredentialService service) => service switch
    {
        CredentialService.Service => "ServiceUsers",
        CredentialService.Rest => "RestUsers",
        _ => throw new ArgumentOutOfRangeException(nameof(service), service, "Only the token services keep users."),
    };

    private static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private SqliteConnection Connect()
    {
        var folder = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString());

        connection.Open();
        Execute(connection, null, Schema);
        return connection;
    }

    private static Dictionary<string, byte[]> ProtectedPasswords(SqliteConnection connection, SqliteTransaction transaction, CredentialService service)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT Name, ProtectedPassword FROM {Table(service)}";

        var passwords = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();

        while (reader.Read())
            passwords[reader.GetString(0)] = (byte[])reader[1];

        return passwords;
    }

    private byte[] ProtectedPassword(PasswordChange change, IReadOnlyDictionary<string, byte[]> stored) => change switch
    {
        PasswordChange.Set set when set.Value.Length > 0 => protector.Protect(set.Value),
        PasswordChange.Keep keep when stored.TryGetValue(keep.StoredName.Trim(), out var kept) => kept,
        PasswordChange.Keep keep => throw new InvalidOperationException($"There is no saved password for '{keep.StoredName}' to keep."),
        _ => throw new ArgumentException("A new user needs a password.", nameof(change)),
    };

    private void UpsertUser(SqliteConnection connection, SqliteTransaction transaction, UserEdit user, IReadOnlyDictionary<string, byte[]> stored)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = user.Service == CredentialService.Rest
            ? """
              INSERT INTO RestUsers (Name, Email, ProtectedPassword, AccountGuid, InternalUserAccountGuid)
              VALUES ($name, $email, $password, $account, $internal)
              """
            : "INSERT INTO ServiceUsers (Name, Email, ProtectedPassword) VALUES ($name, $email, $password)";
        command.Parameters.AddWithValue("$name", user.Name.Trim());
        command.Parameters.AddWithValue("$email", user.Email.Trim());
        command.Parameters.AddWithValue("$password", ProtectedPassword(user.Password, stored));

        if (user.Service == CredentialService.Rest)
        {
            command.Parameters.AddWithValue("$account", user.AccountGuid?.Trim() ?? "");
            command.Parameters.AddWithValue("$internal", string.IsNullOrWhiteSpace(user.InternalUserAccountGuid) ? DBNull.Value : user.InternalUserAccountGuid.Trim());
        }

        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
