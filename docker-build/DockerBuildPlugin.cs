using Gavin.Credentials;
using Gavin.Sdk;

namespace Gavin.Plugins.DockerBuild;

public sealed class DockerBuildPlugin : IGavinPlugin
{
    public string Command => "docker-build";
    public string Description => "Build a Dockerfile locally with the GitHub NuGet feed credential, after Windows Hello approval";

    public string HelpText => """
        Usage:
          gavin docker-build path=<folder> tag=<image tag> [dockerfile=<file>] [--pull] [--no-cache] [--out <file>] [grant=<key>]
          gavin docker-build credentials
          gavin docker-build help

        Builds a Docker image on this machine with 'docker build', supplying the private GitHub
        NuGet feed credential (https://nuget.pkg.github.com/storefeeder) so 'dotnet restore' inside
        the build can reach the feed. Local testing relies on Docker, so this is how a service such
        as sfclassic-service is built locally. It only builds: it never runs 'docker push' and never
        runs the container.

        path=
          The build context folder. Required. Relative paths are resolved against the current directory.
        tag=
          The image tag, for example sfclassic-service:local. Required.
        dockerfile=
          The Dockerfile, relative to path= unless absolute. Defaults to Dockerfile in path=.
        --pull
          Passed to docker: always pull newer base images.
        --no-cache
          Passed to docker: build without the layer cache.
        --out <file>
          Write docker's build output (stdout and stderr, in order) to this file instead of stdout.
          --out=<file> also works. The folder must exist; the file is replaced.
        grant=
          Grant key printed by an earlier approval (--grant <key> also works). A live key skips the
          approval window until it expires.
        credentials
          Open the NuGet feed credential window, confirmed with Windows Hello, to add or change the
          GitHub username and personal access token (read:packages). A blank token keeps the stored one.

        The credential: the GitHub username and token are passed to the docker process as the
        environment variables GitHub_Username and GitHub_PersonalAccessToken, and the command uses
        '--build-arg GitHub_Username --build-arg GitHub_PersonalAccessToken' with no value, so docker
        reads them from its environment. They never appear on a command line, in --out, in an error
        or in this command's output, and are replaced with [redacted] in docker's output as a
        backstop. They are never read from an argument or prompted for in the terminal: a missing
        credential fails naming 'gavin docker-build credentials'. The Dockerfile must declare
        'ARG GitHub_Username' and 'ARG GitHub_PersonalAccessToken'.

        Approval: a build without a live grant opens a window naming the requesting process, its
        ancestors and working directory, confirmed with Windows Hello. Approving prints a grant key
        on stderr, valid for 1 hour or 24 hours as chosen. The window closes itself after 5 minutes.
        With no interactive desktop, or with CI or TF_BUILD set, a build without a live grant fails
        with instructions instead of waiting.

        Before asking for approval it checks that docker.exe exists (on PATH, or under
        %LOCALAPPDATA%\Programs\DockerDesktop where Docker Desktop installs per user) and that the
        docker daemon answers 'docker info'. When Docker Desktop is not running it fails saying so.

        Output: docker's build output goes to stdout, or to --out. This command's own messages
        (progress, the grant key, errors starting 'Error:') go to stderr.

        Exit codes: docker's own exit code once docker build has run; 2 for invalid arguments;
        3 when it refuses before running docker build (docker missing, daemon not reachable,
        credential missing, approval declined or unavailable, --out not writable).

        The credential lives encrypted with Windows DPAPI for the current Windows user in
        %APPDATA%\StoreFeeder\gavin\credentials.db, shared with the sfclassic token commands.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var store = CredentialStore.OpenDefault();
        var dialogs = new WindowDialogs();
        var consent = new TokenConsent(store, dialogs, () => DateTime.UtcNow, Requester.Detect);

        var command = new DockerBuildCommand(
            new DockerTools(DockerLocator.ForCurrentUser(), new DockerInfoProbe(), new ProcessDockerRunner()),
            new FeedAccess(store, new StoreFeedCredentialReader(store), consent, dialogs, new FeedCredentialDialog()),
            PathProbe.Current(),
            HelpText,
            Console.Out,
            Console.Error);

        return await command.RunAsync(args);
    }
}
