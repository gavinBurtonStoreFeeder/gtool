namespace Gavin.Plugins.DockerBuild;

public static class StoreFeederFeed
{
    public const string Url = "https://nuget.pkg.github.com/storefeeder";
    public const string UserNameBuildArg = "GitHub_Username";
    public const string TokenBuildArg = "GitHub_PersonalAccessToken";
}

public static class DockerBuildExitCodes
{
    public const int Succeeded = 0;
    public const int InvalidArguments = 2;
    public const int Refused = 3;
}
