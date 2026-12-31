using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild;

public interface IFeedCredentialReader
{
    StoredFeedCredential? Describe(string feed);

    FeedCredentialLookup ReadForBuild(string feed);
}

public sealed class StoreFeedCredentialReader(CredentialStore store) : IFeedCredentialReader
{
    public StoredFeedCredential? Describe(string feed) => store.FeedCredential(feed);

    public FeedCredentialLookup ReadForBuild(string feed) => store.FeedCredentialForBuild(feed);
}
