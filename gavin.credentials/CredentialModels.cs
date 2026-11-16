namespace Gavin.Credentials;

public enum CredentialService
{
    Service,
    Rest,
}

public static class CredentialServices
{
    public static string Key(this CredentialService service) => service switch
    {
        CredentialService.Service => "service",
        CredentialService.Rest => "rest",
        _ => throw new ArgumentOutOfRangeException(nameof(service)),
    };

    public static string CommandName(this CredentialService service) => service switch
    {
        CredentialService.Service => "get-sfclassic-service-token",
        CredentialService.Rest => "get-sfclassic-rest-token",
        _ => throw new ArgumentOutOfRangeException(nameof(service)),
    };

    public static string DisplayName(this CredentialService service) => service switch
    {
        CredentialService.Service => "sfclassic-service",
        CredentialService.Rest => "V2 REST API",
        _ => throw new ArgumentOutOfRangeException(nameof(service)),
    };
}

public sealed record StoredUser(CredentialService Service, string Name, string Email, string? AccountGuid, string? InternalUserAccountGuid);

public sealed record UserEdit(
    CredentialService Service,
    string Name,
    string Email,
    string? AccountGuid,
    string? InternalUserAccountGuid,
    PasswordChange Password);

public abstract record PasswordChange
{
    private PasswordChange()
    {
    }

    public sealed record Keep(string StoredName) : PasswordChange;

    public sealed record Set(string Value) : PasswordChange
    {
        public override string ToString() => nameof(Set);
    }

    public sealed record NotGiven : PasswordChange;

    public bool IsMissing => this is NotGiven || this is Set { Value.Length: 0 };
}

public abstract record PasswordLookup
{
    private PasswordLookup()
    {
    }

    public sealed record Found(string Password) : PasswordLookup
    {
        public override string ToString() => nameof(Found);
    }

    public sealed record NotStored : PasswordLookup;
}

public sealed record TokenGrant(CredentialService Service, string UserName, DateTime ExpiresUtc);

public sealed record FieldProblem(string Field, string Message);
