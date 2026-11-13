using Microsoft.Extensions.Configuration;

namespace Gavin.Lib;

public sealed class Persona
{
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}

public abstract record PersonaLookup
{
    public sealed record Found(Persona Persona) : PersonaLookup;
    public sealed record NotFound(string Reason) : PersonaLookup;
}

public static class PersonaDirectory
{
    public const string SECRETS_ID = "c71fb439-e8b2-49d3-96bc-aaf61bf08391";
    public const string USERS_PATH = "SfClassicServiceAdapter:Users";

    public static PersonaLookup Find(IReadOnlyDictionary<string, Persona> users, string? userName, string? email, string listCommand)
    {
        if (userName is not null)
        {
            return users.TryGetValue(userName, out var byName)
                ? new PersonaLookup.Found(byName)
                : new PersonaLookup.NotFound($"No user '{userName}'. Run '{listCommand}' to see available users.");
        }

        if (email is not null)
        {
            var byEmail = users.Values.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
            return byEmail is null
                ? new PersonaLookup.NotFound($"No user with email '{email}'. Run '{listCommand}' to see available users.")
                : new PersonaLookup.Found(byEmail);
        }

        return new PersonaLookup.NotFound($"Pass user=<name> or email=<email>. Run '{listCommand}' to see available users.");
    }

    public static Dictionary<string, Persona> LoadFromUserSecrets()
    {
        var config = new ConfigurationBuilder().AddUserSecrets(SECRETS_ID).Build();
        var users = new Dictionary<string, Persona>();
        config.GetSection(USERS_PATH).Bind(users);
        return users;
    }
}
