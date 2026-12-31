using Gavin.Credentials.Dialogs;

namespace Gavin.Credentials;

public interface IFeedCredentialDialog
{
    bool EditSaved(CredentialStore store, string feed);
}

public sealed class FeedCredentialDialog : IFeedCredentialDialog
{
    public bool EditSaved(CredentialStore store, string feed) => DialogThread.Run(() => FeedCredentialWindow.Show(store, feed));
}
