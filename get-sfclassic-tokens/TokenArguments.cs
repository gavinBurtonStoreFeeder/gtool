using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens;

public enum PersonaField
{
    UserName,
    Email,
}

public sealed record Personas(PersonaField Field, IReadOnlyList<string> Values)
{
    public const char Separator = ',';

    public bool IsSingle => Values.Count == 1;

    public string ArgumentName => ArgumentFor(Field);

    public static string ArgumentFor(PersonaField field) => field == PersonaField.Email ? "email=" : "user=";

    public bool Equals(Personas? other) => other is not null && Field == other.Field && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Field, Values.Count);
}

public abstract record TokenArguments
{
    private TokenArguments()
    {
    }

    public sealed record ShowHelp : TokenArguments;

    public sealed record ListUsers : TokenArguments;

    public sealed record EditUsers : TokenArguments;

    public sealed record Acquire(Personas Personas, string? Scope, string? Environment, string? OutFile, string GrantKey) : TokenArguments;

    public sealed record Rejected(string Message) : TokenArguments;

    public static TokenArguments Parse(string[] args, CredentialService service)
    {
        var command = service.CommandName();

        if (args.Length == 0)
            return new Rejected($"Usage: gavin {command} user=<name>[,<name>...] | email=<email>[,<email>...] [env=<name>] [grant=<key>] [--out <file>]  |  list  |  users");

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
            else if (arg.StartsWith("env=", StringComparison.OrdinalIgnoreCase))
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
            return new Rejected($"Pass user=<name> or email=<email>, or a comma-separated list of either. Run 'gavin {command} list' to see available users.");

        var personas = user is not null ? ParsePersonas(PersonaField.UserName, user) : ParsePersonas(PersonaField.Email, email!);

        return personas switch
        {
            PersonasParse.Parsed parsed => new Acquire(parsed.Personas, scope, environment, outFile, grant?.Trim() ?? ""),
            PersonasParse.Invalid invalid => new Rejected(invalid.Message),
            _ => new Rejected("Unrecognised persona list."),
        };
    }

    private abstract record PersonasParse
    {
        public sealed record Parsed(Personas Personas) : PersonasParse;

        public sealed record Invalid(string Message) : PersonasParse;
    }

    private static PersonasParse ParsePersonas(PersonaField field, string value)
    {
        var argument = Personas.ArgumentFor(field);

        if (!value.Contains(Personas.Separator))
            return new PersonasParse.Parsed(new Personas(field, [value]));

        var values = value.Split(Personas.Separator).Select(part => part.Trim()).ToList();

        if (values.Any(part => part.Length == 0))
            return new PersonasParse.Invalid($"{argument}{value} has an empty entry. Separate names with single commas, with nothing before the first or after the last.");

        var repeated = values.GroupBy(part => part, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToList();

        if (repeated.Count > 0)
            return new PersonasParse.Invalid($"{argument}{value} names {string.Join(", ", repeated.Select(name => $"'{name}'"))} more than once. Each user may appear once in a request.");

        return new PersonasParse.Parsed(new Personas(field, values));
    }
}
