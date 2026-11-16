using System.Security.Cryptography;
using System.Text;

namespace Gavin.Credentials;

public static class GrantKeys
{
    public static string New() => Guid.NewGuid().ToString("D");

    public static string Hash(string grantKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(grantKey.Trim().ToLowerInvariant())));
}
