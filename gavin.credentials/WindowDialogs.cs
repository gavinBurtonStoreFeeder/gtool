using Gavin.Credentials.Dialogs;

namespace Gavin.Credentials;

public sealed class WindowDialogs : ICredentialDialogs
{
    public bool CanShowWindows => DialogThread.CanShowWindows;

    public void AskConsent(ConsentRequest request, CredentialStore store) =>
        DialogThread.Run(() =>
        {
            ConsentWindow.Show(request, store);
            return true;
        });

    public Task<bool> ConfirmIdentityAsync(string message) => WindowsVerification.ConfirmAsync(IntPtr.Zero, message);

    public bool EditUsers(CredentialStore store) => DialogThread.Run(() => UsersWindow.Show(store));
}
