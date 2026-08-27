using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Gavin.Sdk;

namespace Gavin.Plugins.GetToken;

public sealed class GetTokenPlugin : IGavinPlugin
{
    public string Command => "get-sfclassic-service-token";
    public string Description => "Acquire a bearer token for sfclassic-service via password grant";

    public string HelpText => """
        Usage:
          gavin get-sfclassic-service-token user=<name> [scope=<scopes>] [--out <file>]
          gavin get-sfclassic-service-token email=<email> [scope=<scopes>] [--out <file>]
          gavin get-sfclassic-service-token list
          gavin get-sfclassic-service-token help

        user=    Name of the user (the key in the config, e.g. 3pl, kaaj-multi-admin).
        email=   Email of the user to authenticate as.
        scope=   Space-separated scopes to request, overriding the configured default.
                 The scope determines the token's audience, so a token for one API is
                 rejected by another: use "sf.paperwork.api sf.user" for the Paperwork API.
        list     Show available users (names and emails, no passwords).
        --out    Write the token to a file instead of stdout.

        Users and passwords are stored in user secrets.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
            return Error("Usage: gavin get-sfclassic-service-token user=<name> | email=<email> [--out <file>]  |  list");

        var options = LoadOptions();
        if (options is null)
            return 1;

        if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            return ListUsers(options);

        string? userName = null;
        string? email = null;
        string? outFile = null;
        string? scope = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("user=", StringComparison.OrdinalIgnoreCase))
                userName = args[i][5..];
            else if (args[i].StartsWith("email=", StringComparison.OrdinalIgnoreCase))
                email = args[i][6..];
            else if (args[i].StartsWith("scope=", StringComparison.OrdinalIgnoreCase))
                scope = args[i][6..];
            else if (args[i] == "--out" && i + 1 < args.Length)
                outFile = args[++i];
        }

        if (scope is not null && scope.Length == 0)
            return Error("scope= was given with no value. Omit it to use the configured default.");

        UserOptions? user = null;

        if (userName is not null)
        {
            if (!options.Users.TryGetValue(userName, out user))
                return Error($"No user '{userName}'. Run 'gavin get-sfclassic-service-token list' to see available users.");
        }
        else if (email is not null)
        {
            user = options.Users.Values.FirstOrDefault(u =>
                string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
            if (user is null)
                return Error($"No user with email '{email}'. Run 'gavin get-sfclassic-service-token list' to see available users.");
        }
        else
        {
            return Error("Pass user=<name> or email=<email>. Run 'gavin get-sfclassic-service-token list' to see available users.");
        }

        return await AcquireToken(options, user, outFile, scope);
    }

    private static int ListUsers(SfClassicServiceAdapterOptions options)
    {
        if (options.Users.Count == 0)
        {
            Console.WriteLine("No users configured.");
            return 0;
        }

        Console.WriteLine("Available users:");
        Console.WriteLine();
        foreach (var (key, user) in options.Users)
            Console.WriteLine($"  {key}: {user.Email}");

        return 0;
    }

    private async Task<int> AcquireToken(SfClassicServiceAdapterOptions options, UserOptions user, string? outFile, string? scope)
    {
        if (string.IsNullOrEmpty(user.Email))
            return Error($"No Email configured for this user.");

        if (string.IsNullOrEmpty(user.Password))
            return Error($"No password configured for '{user.Email}'. Add it to user secrets.");

        using var http = new HttpClient();
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = user.Email,
            ["password"] = user.Password,
            ["scope"] = scope ?? options.Scopes,
            ["client_id"] = options.ClientId,
        };

        var response = await http.PostAsync(options.TokenEndpoint, new FormUrlEncodedContent(form));
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"FAIL: HTTP {(int)response.StatusCode} from {options.TokenEndpoint}");
            Console.Error.WriteLine(body);
            return 1;
        }

        var doc = JsonDocument.Parse(body);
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

    private SfClassicServiceAdapterOptions? LoadOptions()
    {
        var pluginDir = Path.GetDirectoryName(typeof(GetTokenPlugin).Assembly.Location)!;
        var config = new ConfigurationBuilder()
            .SetBasePath(pluginDir)
            .AddJsonFile("appsettings.json", optional: true)
            .AddUserSecrets("c71fb439-e8b2-49d3-96bc-aaf61bf08391")
            .Build();

        var section = config.GetSection(SfClassicServiceAdapterOptions.CONFIG_PATH);
        if (!section.Exists())
        {
            Console.Error.WriteLine($"Config section '{SfClassicServiceAdapterOptions.CONFIG_PATH}' not found. Check appsettings.json and user secrets.");
            return null;
        }

        var options = new SfClassicServiceAdapterOptions();
        section.Bind(options);

        if (string.IsNullOrEmpty(options.TokenEndpoint) || string.IsNullOrEmpty(options.ClientId))
        {
            Console.Error.WriteLine($"{SfClassicServiceAdapterOptions.CONFIG_PATH}:TokenEndpoint or ClientId missing from config.");
            return null;
        }

        return options;
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
