using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public abstract record TokenArguments
{
    private TokenArguments()
    {
    }

    public sealed record ShowHelp : TokenArguments;

    public sealed record ListUsers : TokenArguments;

    public sealed record EditUsers : TokenArguments;

    public sealed record Acquire(string? User, string? Email, string? Scope, string? Environment, string? OutFile, string GrantKey) : TokenArguments;

    public sealed record Rejected(string Message) : TokenArguments;

    public static TokenArguments Parse(string[] args, CredentialService service)
    {
        var command = service.CommandName();

        if (args.Length == 0)
            return new Rejected($"Usage: gavin {command} user=<name> | email=<email> [grant=<key>] [--out <file>]  |  list  |  users");

        if (args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
            return new ShowHelp();

        if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            return new ListUsers();

        if (args[0].Equals("users", StringComparison.OrdinalIgnoreCase))
            return new EditUsers();

        string? user = null, email = null, scope = null, environment = null, outFile = null, grant = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (arg.StartsWith("user=", StringComparison.OrdinalIgnoreCase))
                user = arg[5..];
            else if (arg.StartsWith("email=", StringComparison.OrdinalIgnoreCase))
                email = arg[6..];
            else if (service == CredentialService.Service && arg.StartsWith("scope=", StringComparison.OrdinalIgnoreCase))
                scope = arg[6..];
            else if (service == CredentialService.Rest && arg.StartsWith("env=", StringComparison.OrdinalIgnoreCase))
                environment = arg[4..];
            else if (arg.StartsWith("grant=", StringComparison.OrdinalIgnoreCase))
                grant = arg[6..];
            else if (arg == "--grant" && i + 1 < args.Length)
                grant = args[++i];
            else if (arg == "--out" && i + 1 < args.Length)
                outFile = args[++i];
        }

        if (scope is not null && scope.Length == 0)
            return new Rejected("scope= was given with no value. Omit it to use the configured default.");

        if (grant is not null && grant.Trim().Length == 0)
            return new Rejected("grant= was given with no value. Omit it to be asked in a window, or pass the key printed by an earlier approval.");

        if (user is null && email is null)
            return new Rejected($"Pass user=<name> or email=<email>. Run 'gavin {command} list' to see available users.");

        return new Acquire(user, email, scope, environment, outFile, grant?.Trim() ?? "");
    }
}
