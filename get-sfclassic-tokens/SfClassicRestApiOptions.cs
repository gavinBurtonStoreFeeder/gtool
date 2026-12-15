namespace Gavin.Plugins.SfClassicTokens;

public sealed class SfClassicRestApiOptions
{
    public const string CONFIG_PATH = "SfClassicRestApi";

    public string TokenEndpoint { get; set; } = "";

    public Dictionary<string, string> Environments { get; set; } = new();

    public TokenEndpoints ToEndpoints() => new(CONFIG_PATH, TokenEndpoint, Environments);
}
