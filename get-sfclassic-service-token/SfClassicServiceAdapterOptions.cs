namespace Gavin.Plugins.GetToken;

public sealed class SfClassicServiceAdapterOptions
{
    public const string CONFIG_PATH = "SfClassicServiceAdapter";

    public string TokenEndpoint { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Scopes { get; set; } = "sf.web.api sf.user";
    public Dictionary<string, UserOptions> Users { get; set; } = new();
}

public sealed class UserOptions
{
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}
