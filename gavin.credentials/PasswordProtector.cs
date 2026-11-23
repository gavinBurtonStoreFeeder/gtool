using System.Security.Cryptography;
using System.Text;

namespace Gavin.Credentials;

public interface IPasswordProtector
{
    byte[] Protect(string password);

    string Unprotect(byte[] protectedPassword);
}

public sealed class PasswordProtector : IPasswordProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StoreFeeder gavin sfclassic token credentials");

    public byte[] Protect(string password)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Stored passwords are protected with Windows DPAPI, so they need Windows.");

        return ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser);
    }

    public string Unprotect(byte[] protectedPassword)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Stored passwords are protected with Windows DPAPI, so they need Windows.");

        return Encoding.UTF8.GetString(ProtectedData.Unprotect(protectedPassword, Entropy, DataProtectionScope.CurrentUser));
    }
}
