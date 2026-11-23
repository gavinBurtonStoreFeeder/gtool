using Microsoft.Extensions.Configuration;

namespace Gavin.Plugins.SfClassicTokens;

public abstract record SettingsLoad<T>
{
    private SettingsLoad()
    {
    }

    public sealed record Loaded(T Options) : SettingsLoad<T>;

    public sealed record Unusable(string Message) : SettingsLoad<T>;
}

public static class TokenSettingsFile
{
    public static SettingsLoad<SfClassicServiceAdapterOptions> LoadService(string directory)
    {
        var section = Configuration(directory).GetSection(SfClassicServiceAdapterOptions.CONFIG_PATH);

        if (!section.Exists())
            return new SettingsLoad<SfClassicServiceAdapterOptions>.Unusable($"Config section '{SfClassicServiceAdapterOptions.CONFIG_PATH}' not found. Check appsettings.json.");

        var options = new SfClassicServiceAdapterOptions();
        section.Bind(options);

        return string.IsNullOrEmpty(options.TokenEndpoint) || string.IsNullOrEmpty(options.ClientId)
            ? new SettingsLoad<SfClassicServiceAdapterOptions>.Unusable($"{SfClassicServiceAdapterOptions.CONFIG_PATH}:TokenEndpoint or ClientId missing from config.")
            : new SettingsLoad<SfClassicServiceAdapterOptions>.Loaded(options);
    }

    public static SettingsLoad<SfClassicRestApiOptions> LoadRest(string directory)
    {
        var section = Configuration(directory).GetSection(SfClassicRestApiOptions.CONFIG_PATH);

        if (!section.Exists())
            return new SettingsLoad<SfClassicRestApiOptions>.Unusable($"Config section '{SfClassicRestApiOptions.CONFIG_PATH}' not found. Check appsettings.json.");

        var options = new SfClassicRestApiOptions();
        section.Bind(options);
        return new SettingsLoad<SfClassicRestApiOptions>.Loaded(options);
    }

    private static IConfigurationRoot Configuration(string directory) =>
        new ConfigurationBuilder()
            .SetBasePath(directory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Local.json", optional: true)
            .Build();
}
