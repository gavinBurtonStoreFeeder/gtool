using System.Security.Cryptography;
using System.Text;

namespace Gavin.Plugins.BetterAuthSignIn;

public sealed record PkcePair(string Verifier, string Challenge);

public static class Pkce
{
    public static PkcePair Generate() => FromVerifier(Base64Url(RandomNumberGenerator.GetBytes(32)));

    public static PkcePair FromVerifier(string verifier) =>
        new(verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));

    public static string RandomState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
