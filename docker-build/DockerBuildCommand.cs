using System.ComponentModel;
using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild;

public sealed record DockerTools(IDockerLocator Locator, IDockerDaemonProbe Daemon, IDockerRunner Runner);

public sealed record FeedAccess(
    CredentialStore Store,
    IFeedCredentialReader Reader,
    TokenConsent Consent,
    ICredentialDialogs Dialogs,
    IFeedCredentialDialog CredentialWindow);

public sealed class DockerBuildCommand(
    DockerTools docker,
    FeedAccess feed,
    PathProbe paths,
    string helpText,
    TextWriter output,
    TextWriter error)
{
    public const string Feed = StoreFeederFeed.Url;
    public const string CredentialsCommand = "gavin docker-build credentials";
    public const string DockerDesktopFolder = @"%LOCALAPPDATA%\Programs\DockerDesktop";

    public static IReadOnlyList<string> BuildArguments(BuildRequest request)
    {
        var arguments = new List<string>
        {
            "build",
            "--file", request.DockerfilePath,
            "--tag", request.Tag,
            "--build-arg", StoreFeederFeed.UserNameBuildArg,
            "--build-arg", StoreFeederFeed.TokenBuildArg,
            "--progress", "plain",
        };

        if (request.Pull)
            arguments.Add("--pull");

        if (request.NoCache)
            arguments.Add("--no-cache");

        arguments.Add(request.ContextPath);
        return arguments;
    }

    public async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        switch (DockerBuildArguments.Parse(args, paths))
        {
            case DockerBuildArguments.ShowHelp:
                output.WriteLine(helpText);
                return DockerBuildExitCodes.Succeeded;

            case DockerBuildArguments.EditCredentials:
                return await EditCredentialsAsync();

            case DockerBuildArguments.Rejected rejected:
                foreach (var problem in rejected.Problems)
                    error.WriteLine($"Error: {problem.Field}: {problem.Message}");

                error.WriteLine("Run 'gavin docker-build help' for usage.");
                return DockerBuildExitCodes.InvalidArguments;

            case DockerBuildArguments.Build build:
                return await BuildAsync(build.Request);

            default:
                throw new InvalidOperationException("Unhandled docker-build argument outcome.");
        }
    }

    private async Task<int> EditCredentialsAsync()
    {
        if (!feed.Dialogs.CanShowWindows)
            return Refuse($"'{CredentialsCommand}' opens a window, and none can be shown here (no interactive desktop, or CI or TF_BUILD is set).");

        if (!await feed.Dialogs.ConfirmIdentityAsync("Open the gavin NuGet feed credential window"))
            return Refuse("Opening the NuGet feed credential window was not confirmed.");

        output.WriteLine(feed.CredentialWindow.EditSaved(feed.Store, Feed) ? "Credential saved." : "Nothing saved.");
        return DockerBuildExitCodes.Succeeded;
    }

    private async Task<int> BuildAsync(BuildRequest request)
    {
        if (docker.Locator.Locate() is not DockerLocation.Found found)
            return Refuse($"docker.exe was not found on PATH or under {DockerDesktopFolder}. Install Docker Desktop, which installs per user under {DockerDesktopFolder}, then run this again.");

        if (await docker.Daemon.ProbeAsync(found.ExecutablePath) is DaemonProbe.Unreachable unreachable)
            return Refuse($"The docker daemon is not reachable ({unreachable.Reason}). Start Docker Desktop from {DockerDesktopFolder}, wait until it reports that the engine is running, then run this again.");

        if (feed.Reader.Describe(Feed) is null)
            return Refuse($"No credential is stored for {Feed}. Add the GitHub username and personal access token in the NuGet feed credential window: run '{CredentialsCommand}' on the desktop.");

        var consent = feed.Consent.Ensure(CredentialService.NuGetFeed, Feed, request.GrantKey);

        if (!consent.IsApproved)
            return Refuse(ExplainRefusal(consent));

        if (consent.IsNewGrant)
            error.WriteLine($"Grant: {consent.GrantKey} for the {CredentialService.NuGetFeed.DisplayName()}, valid until {consent.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}. Pass grant={consent.GrantKey} to build again without asking.");

        if (OpenSink(request.OutFile) is not { } sink)
            return DockerBuildExitCodes.Refused;

        using (sink)
        {
            if (feed.Reader.ReadForBuild(Feed) is not FeedCredentialLookup.Found credential)
                return Refuse($"The credential for {Feed} was removed before it could be read. Add it again with '{CredentialsCommand}'.");

            return await RunBuildAsync(request, found.ExecutablePath, credential, sink);
        }
    }

    private async Task<int> RunBuildAsync(BuildRequest request, string dockerExecutable, FeedCredentialLookup.Found credential, OutputSink sink)
    {
        var redactor = new SecretRedactor(credential.UserName, credential.Token);
        var environment = new Dictionary<string, string>
        {
            [StoreFeederFeed.UserNameBuildArg] = credential.UserName,
            [StoreFeederFeed.TokenBuildArg] = credential.Token,
        };

        error.WriteLine($"Building {request.Tag} from {request.DockerfilePath} with context {request.ContextPath}.");

        int exitCode;

        try
        {
            exitCode = await docker.Runner.RunAsync(dockerExecutable, BuildArguments(request), environment, line => sink.Writer.WriteLine(redactor.Redact(line)));
        }
        catch (Win32Exception exception)
        {
            return Refuse($"{dockerExecutable} could not be started: {redactor.Redact(exception.Message)}");
        }

        sink.Writer.Flush();
        error.WriteLine($"docker build exited with code {exitCode}.");

        if (sink.FilePath is not null)
            output.WriteLine($"Build output written to {sink.FilePath}");

        return exitCode;
    }

    private OutputSink? OpenSink(string? outFile)
    {
        if (outFile is null)
            return new OutputSink(output, null, ownsWriter: false);

        try
        {
            var writer = new StreamWriter(new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            return new OutputSink(writer, outFile, ownsWriter: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WriteError($"--out {outFile} could not be opened for writing: {exception.Message}");
            return null;
        }
    }

    private string ExplainRefusal(ConsentResult consent) => consent.Outcome switch
    {
        ConsentOutcome.WindowUnavailable =>
            $"Using the {CredentialService.NuGetFeed.DisplayName()} credential needs approval in a window, and none can be shown here (no interactive desktop, or CI or TF_BUILD is set). "
            + "Run the same build once on the desktop, then pass the grant key it prints as grant=<key> while it is live.",
        _ => $"Using the {CredentialService.NuGetFeed.DisplayName()} credential was not approved, so nothing was built.",
    };

    private int Refuse(string message)
    {
        WriteError(message);
        return DockerBuildExitCodes.Refused;
    }

    private void WriteError(string message) => error.WriteLine($"Error: {message}");

    private sealed class OutputSink(TextWriter writer, string? filePath, bool ownsWriter) : IDisposable
    {
        public TextWriter Writer { get; } = writer;

        public string? FilePath { get; } = filePath;

        public void Dispose()
        {
            if (ownsWriter)
                Writer.Dispose();
        }
    }
}
