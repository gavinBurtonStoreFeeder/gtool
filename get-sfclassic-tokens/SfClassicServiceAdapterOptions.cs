namespace Gavin.Plugins.SfClassicTokens;

public sealed class SfClassicServiceAdapterOptions
{
    public const string CONFIG_PATH = "SfClassicServiceAdapter";

    public string TokenEndpoint { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Scopes { get; set; } = "sf.web.api sf.user";
}
