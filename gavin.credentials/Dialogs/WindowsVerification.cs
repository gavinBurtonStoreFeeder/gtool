#if WINDOWS
using System.Runtime.InteropServices;
using System.Text;
using Windows.Security.Credentials.UI;
#endif

namespace Gavin.Credentials.Dialogs;

public static class WindowsVerification
{
#if WINDOWS
    public static async Task<bool> ConfirmAsync(IntPtr window, string message)
    {
        try
        {
            if (await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available)
            {
                var result = window != IntPtr.Zero
                    ? await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, message)
                    : await UserConsentVerifier.RequestVerificationAsync(message);

                return result == UserConsentVerificationResult.Verified;
            }
        }
        catch (Exception)
        {
        }

        return PasswordPrompt.Confirm(window, message);
    }
#else
    public static Task<bool> ConfirmAsync(IntPtr window, string message) => Task.FromResult(false);
#endif
}

#if WINDOWS
internal static class PasswordPrompt
{
    private const int EnumerateCurrentUser = 0x200;
    private const int LogonInteractive = 2;
    private const int DefaultProvider = 0;
    private const int MaxLength = 513;

    public static bool Confirm(IntPtr window, string message)
    {
        var info = new CredentialUiInfo
        {
            Size = Marshal.SizeOf<CredentialUiInfo>(),
            Parent = window,
            Message = message,
            Caption = "Confirm it is you",
        };

        uint package = 0;
        var save = false;

        if (CredUIPromptForWindowsCredentialsW(ref info, 0, ref package, IntPtr.Zero, 0, out var buffer, out var size, ref save, EnumerateCurrentUser) != 0)
            return false;

        var user = new StringBuilder(MaxLength);
        var domain = new StringBuilder(MaxLength);
        var password = new StringBuilder(MaxLength);
        int userLength = MaxLength, domainLength = MaxLength, passwordLength = MaxLength;

        try
        {
            if (!CredUnPackAuthenticationBufferW(0, buffer, size, user, ref userLength, domain, ref domainLength, password, ref passwordLength))
                return false;

            var name = user.ToString();
            var domainName = domain.ToString();
            var separator = name.IndexOf('\\');

            if (domainName.Length == 0 && separator > 0)
            {
                domainName = name[..separator];
                name = name[(separator + 1)..];
            }

            if (!LogonUserW(name, domainName, password.ToString(), LogonInteractive, DefaultProvider, out var token))
                return false;

            CloseHandle(token);
            return true;
        }
        finally
        {
            password.Clear();
            CoTaskMemFree(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredentialUiInfo
    {
        public int Size;
        public IntPtr Parent;
        public string Message;
        public string Caption;
        public IntPtr Banner;
    }

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern int CredUIPromptForWindowsCredentialsW(
        ref CredentialUiInfo info,
        int authError,
        ref uint authPackage,
        IntPtr inBuffer,
        uint inBufferSize,
        out IntPtr outBuffer,
        out uint outBufferSize,
        ref bool save,
        int flags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredUnPackAuthenticationBufferW(
        int flags,
        IntPtr buffer,
        uint size,
        StringBuilder userName,
        ref int maxUserName,
        StringBuilder domainName,
        ref int maxDomainName,
        StringBuilder password,
        ref int maxPassword);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(string user, string domain, string password, int logonType, int provider, out IntPtr token);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pointer);
}
#endif
