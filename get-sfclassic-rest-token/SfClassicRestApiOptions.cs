namespace Gavin.Plugins.GetRestToken;

public sealed class SfClassicRestApiOptions
{
    public const string CONFIG_PATH = "SfClassicRestApi";

    /// <summary>
    /// Full URL of the OWIN token endpoint, e.g. http://localhost/StoreFeederAPIRest/Token.
    /// Named environments can override it with <see cref="Environments"/>.
    /// </summary>
    public string TokenEndpoint { get; set; } = "";

    /// <summary>
    /// Optional named token endpoints, selected with env=&lt;name&gt;. Falls back to
    /// <see cref="TokenEndpoint"/> when no environment is given.
    /// </summary>
    public Dictionary<string, string> Environments { get; set; } = new();

    public Dictionary<string, RestUserOptions> Users { get; set; } = new();
}

public sealed class RestUserOptions
{
    public string Email { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>
    /// The account to act on, sent as client_id. The v2 REST provider requires this to be a
    /// GUID and rejects the request during client validation if it is missing.
    /// </summary>
    public string AccountGuid { get; set; } = "";

    /// <summary>
    /// Only for internal (StoreFeeder staff) users impersonating another account. When set it is
    /// sent as internal_client_id, and the provider then treats AccountGuid as the *target*
    /// account and this as the account the credentials actually belong to.
    /// </summary>
    public string InternalUserAccountGuid { get; set; } = "";
}
