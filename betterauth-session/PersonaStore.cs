using Microsoft.Extensions.Configuration;

namespace Gavin.Plugins.BetterAuthSession;

public sealed record Persona(string Email, string Password);

public sealed record PersonaSet(bool IsLoaded, IReadOnlyDictionary<string, Persona> Personas, string LoadProblem)
{
    public static PersonaSet Loaded(IReadOnlyDictionary<string, Persona> personas) => new(true, personas, "");

    public static PersonaSet NotLoaded(string problem) => new(false, new Dictionary<string, Persona>(), problem);
}

public static class PersonaStore
{
    public const string UserSecretsId = "c71fb439-e8b2-49d3-96bc-aaf61bf08391";
    public const string UsersSection = "SfClassicServiceAdapter:Users";

    public static PersonaSet LoadFromUserSecrets()
    {
        var config = new ConfigurationBuilder()
            .AddUserSecrets(UserSecretsId)
            .Build();

        var section = config.GetSection(UsersSection);
        if (!section.Exists())
            return PersonaSet.NotLoaded($"Config section '{UsersSection}' not found in user secrets {UserSecretsId}.");

        var personas = new Dictionary<string, Persona>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetChildren())
            personas[child.Key] = new Persona(child["Email"] ?? "", child["Password"] ?? "");

        return PersonaSet.Loaded(personas);
    }
}
