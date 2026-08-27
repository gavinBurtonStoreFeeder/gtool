using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Gavin.Sdk;

namespace Gavin.Plugins.GetRestToken;

/// <summary>
/// Sibling of get-sfclassic-service-token, but for the V2 REST API (StoreFeederAPIRest).
/// That API uses its own OWIN password grant at /Token rather than IdentityServer, and it
/// requires client_id to be the caller's account GUID.
/// </summary>
public sealed class GetRestTokenPlugin : IGavinPlugin
{
    public string Command => "get-sfclassic-rest-token";
    public string Description => "Acquire a bearer token for the V2 REST API (StoreFeederAPIRest) via password grant";

    public string HelpText => """
        Usage:
          gavin get-sfclassic-rest-token user=<name> [env=<name>] [--out <file>]
          gavin get-sfclassic-rest-token email=<email> [env=<name>] [--out <file>]
          gavin get-sfclassic-rest-token list
          gavin get-sfclassic-rest-token help

        user=    Name of the user (the key in the config, e.g. kaaj-multi-admin).
        email=   Email of the user to authenticate as.
        env=     Named token endpoint from SfClassicRestApi:Environments (e.g. local, dev01).
                 Omit to use SfClassicRestApi:TokenEndpoint.
        list     Show available users and environments (no passwords).
        --out    Write the token to a file instead of stdout.

        This is the V2 REST API, not sfclassic-service. It posts to the OWIN /Token endpoint
        with grant_type=password and client_id set to the user's account GUID; the provider
        rejects the request outright if client_id is absent or is not a GUID.

        Users, passwords and account GUIDs are stored in user secrets
        (UserSecretsId b8af256f-a453-46f1-bd1d-bf43c278d586 - deliberately separate from the
        sfclassic-service plugin's store).
        """;

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
            return Error("Usage: gavin get-sfclassic-rest-token user=<name> | email=<email> [env=<name>] [--out <file>]  |  list");

        var options = LoadOptions();
        if (options is null)
            return 1;

        if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            return ListUsers(options);

        string? userName = null;
        string? email = null;
        string? envName = null;
        string? outFile = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("user=", StringComparison.OrdinalIgnoreCase))
                userName = args[i][5..];
            else if (args[i].StartsWith("email=", StringComparison.OrdinalIgnoreCase))
                email = args[i][6..];
            else if (args[i].StartsWith("env=", StringComparison.OrdinalIgnoreCase))
                envName = args[i][4..];
            else if (args[i] == "--out" && i + 1 < args.Length)
                outFile = args[++i];
        }

        RestUserOptions? user;

        if (userName is not null)
        {
            if (!options.Users.TryGetValue(userName, out user))
                return Error($"No user '{userName}'. Run 'gavin get-sfclassic-rest-token list' to see available users.");
        }
        else if (email is not null)
        {
            user = options.Users.Values.FirstOrDefault(u =>
                string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
            if (user is null)
                return Error($"No user with email '{email}'. Run 'gavin get-sfclassic-rest-token list' to see available users.");
        }
        else
        {
            return Error("Pass user=<name> or email=<email>. Run 'gavin get-sfclassic-rest-token list' to see available users.");
        }

        var endpoint = ResolveEndpoint(options, envName);
        if (endpoint is null)
            return 1;

        return await AcquireToken(endpoint, user, outFile);
    }

    private static string? ResolveEndpoint(SfClassicRestApiOptions options, string? envName)
    {
        if (envName is null)
        {
            if (string.IsNullOrEmpty(options.TokenEndpoint))
            {
                Console.Error.WriteLine($"No default {SfClassicRestApiOptions.CONFIG_PATH}:TokenEndpoint configured. Pass env=<name> or set one.");
                return null;
            }
            return options.TokenEndpoint;
        }

        if (!options.Environments.TryGetValue(envName, out var endpoint) || string.IsNullOrEmpty(endpoint))
        {
            var known = options.Environments.Count == 0 ? "(none configured)" : string.Join(", ", options.Environments.Keys);
            Console.Error.WriteLine($"No environment '{envName}'. Known: {known}");
            return null;
        }

        return endpoint;
    }

    private static int ListUsers(SfClassicRestApiOptions options)
    {
        if (options.Users.Count == 0)
        {
            Console.WriteLine("No users configured.");
        }
        else
        {
            Console.WriteLine("Available users:");
            Console.WriteLine();
            foreach (var (key, user) in options.Users)
            {
                var internalNote = string.IsNullOrEmpty(user.InternalUserAccountGuid) ? "" : "  (internal user)";
                Console.WriteLine($"  {key}: {user.Email}  account {user.AccountGuid}{internalNote}");
            }
        }

        Console.WriteLine();
        if (!string.IsNullOrEmpty(options.TokenEndpoint))
            Console.WriteLine($"Default endpoint: {options.TokenEndpoint}");

        if (options.Environments.Count > 0)
        {
            Console.WriteLine("Environments:");
            foreach (var (key, url) in options.Environments)
                Console.WriteLine($"  {key}: {url}");
        }

        return 0;
    }

    private static async Task<int> AcquireToken(string endpoint, RestUserOptions user, string? outFile)
    {
        if (string.IsNullOrEmpty(user.Email))
            return Error("No Email configured for this user.");

        if (string.IsNullOrEmpty(user.Password))
            return Error($"No password configured for '{user.Email}'. Add it to user secrets.");

        if (string.IsNullOrEmpty(user.AccountGuid))
            return Error($"No AccountGuid configured for '{user.Email}'. The V2 REST API sends it as client_id and rejects the request without it.");

        if (!Guid.TryParse(user.AccountGuid, out _))
            return Error($"AccountGuid '{user.AccountGuid}' for '{user.Email}' is not a GUID. The provider rejects a non-GUID client_id as invalid_client.");

        using var http = new HttpClient();
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = user.Email,
            ["password"] = user.Password,
            ["client_id"] = user.AccountGuid,
        };

        // Internal (StoreFeeder staff) users impersonating another account: the provider takes
        // client_id as the target account and internal_client_id as the account the credentials
        // belong to, so this pair is deliberately the way round it looks.
        if (!string.IsNullOrEmpty(user.InternalUserAccountGuid))
            form["internal_client_id"] = user.InternalUserAccountGuid;

        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(endpoint, new FormUrlEncodedContent(form));
        }
        catch (Exception ex)
        {
            return Error($"FAIL: could not reach {endpoint} - {ex.Message}");
        }

        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"FAIL: HTTP {(int)response.StatusCode} from {endpoint}");
            Console.Error.WriteLine(body);
            return 1;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            Console.Error.WriteLine($"FAIL: {endpoint} did not return JSON. First 200 chars:");
            Console.Error.WriteLine(body.Length > 200 ? body[..200] : body);
            return 1;
        }

        if (!doc.RootElement.TryGetProperty("access_token", out var tokenProp))
        {
            Console.Error.WriteLine("FAIL: response has no access_token");
            Console.Error.WriteLine(body);
            return 1;
        }

        var token = tokenProp.GetString()!;

        if (outFile is not null)
        {
            await File.WriteAllTextAsync(outFile, token);
            Console.WriteLine($"Token written to {outFile}");
        }
        else
        {
            Console.Write(token);
        }

        return 0;
    }

    private static SfClassicRestApiOptions? LoadOptions()
    {
        var pluginDir = Path.GetDirectoryName(typeof(GetRestTokenPlugin).Assembly.Location)!;
        var config = new ConfigurationBuilder()
            .SetBasePath(pluginDir)
            .AddJsonFile("appsettings.json", optional: true)
            .AddUserSecrets("b8af256f-a453-46f1-bd1d-bf43c278d586")
            .Build();

        var section = config.GetSection(SfClassicRestApiOptions.CONFIG_PATH);
        if (!section.Exists())
        {
            Console.Error.WriteLine($"Config section '{SfClassicRestApiOptions.CONFIG_PATH}' not found. Check appsettings.json and user secrets.");
            return null;
        }

        var options = new SfClassicRestApiOptions();
        section.Bind(options);
        return options;
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
