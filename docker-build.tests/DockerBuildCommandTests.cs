using System.Text;
using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild.Tests;

public sealed class DockerBuildCommandTests
{
    [Fact]
    public async Task BuildPassesTheCredentialThroughTheEnvironmentAndNamesOnlyTheBuildArgs()
    {
        using var rig = new Rig();

        var exit = await rig.RunAsync("path=service", "tag=sfclassic-service:local");

        exit.Should().Be(0);
        var call = rig.Runner.Calls.Should().ContainSingle().Subject;
        call.Executable.Should().Be(Rig.DockerPath);
        call.Environment.Should().Equal(new Dictionary<string, string>
        {
            [StoreFeederFeed.UserNameBuildArg] = Rig.FakeUser,
            [StoreFeederFeed.TokenBuildArg] = Rig.FakeToken,
        });
        call.Arguments.Should().ContainInConsecutiveOrder("--build-arg", StoreFeederFeed.UserNameBuildArg);
        call.Arguments.Should().ContainInConsecutiveOrder("--build-arg", StoreFeederFeed.TokenBuildArg);
        call.Arguments.Should().NotContain(argument => argument.Contains('=') && argument.StartsWith("GitHub_", StringComparison.Ordinal));
        call.Arguments[^1].Should().Be(rig.ContextFolder);
        rig.AssertNoSecretAnywhere();
    }

    [Fact]
    public async Task SecretValuesInDockerOutputAreRedactedFromStdout()
    {
        using var rig = new Rig();
        rig.Runner.LinesToEmit.AddRange(
        [
            "#5 [build 2/6] RUN dotnet restore",
            $"warn: token {Rig.FakeToken} rejected",
            $"user {Rig.FakeUser} on feed",
            $"url-encoded {Uri.EscapeDataString(Rig.FakeToken)}",
            $"Authorization: Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Rig.FakeUser}:{Rig.FakeToken}"))}",
        ]);

        await rig.RunAsync("path=service", "tag=svc:local");

        var output = rig.Output.ToString();
        output.Should().Contain("#5 [build 2/6] RUN dotnet restore");
        output.Should().Contain($"warn: token {SecretRedactor.Mask} rejected");
        output.Should().Contain($"Authorization: Basic {SecretRedactor.Mask}");
        rig.AssertNoSecretAnywhere();
    }

    [Fact]
    public async Task OutFileReceivesTheRedactedBuildOutputAndStdoutOnlyTheSummary()
    {
        using var rig = new Rig();
        rig.Runner.LinesToEmit.AddRange(["step one", $"leaked {Rig.FakeToken} here", "step two"]);
        var outFile = Path.Combine(rig.Folder, "build.log");

        var exit = await rig.RunAsync("path=service", "tag=svc:local", "--out", "build.log");

        exit.Should().Be(0);
        var written = await File.ReadAllTextAsync(outFile);
        written.Should().Contain("step one").And.Contain("step two").And.Contain($"leaked {SecretRedactor.Mask} here");
        rig.Output.ToString().Should().NotContain("step one").And.Contain($"Build output written to {outFile}");
        rig.AssertNoSecretAnywhere(written);
    }

    [Fact]
    public async Task DockerExitCodeIsPropagated()
    {
        using var rig = new Rig();
        rig.Runner.ExitCode = 17;
        rig.Runner.LinesToEmit.Add("error NU1301: Unable to load the service index");

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(17);
        rig.Error.ToString().Should().Contain("docker build exited with code 17");
        rig.AssertNoSecretAnywhere();
    }

    [Fact]
    public async Task DockerNotInstalledRefusesBeforeAnythingElse()
    {
        using var rig = new Rig();
        rig.Locator = new FakeLocator(new DockerLocation.NotInstalled([@"C:\nowhere\docker.exe"]));

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("docker.exe was not found").And.Contain(DockerBuildCommand.DockerDesktopFolder);
        rig.Daemon.Probed.Should().BeEmpty();
        rig.Dialogs.ConsentRequests.Should().BeEmpty();
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task DaemonDownRefusesBeforeApprovalNamingDockerDesktop()
    {
        using var rig = new Rig();
        rig.Daemon = new FakeDaemon(new DaemonProbe.Unreachable("error during connect: open //./pipe/dockerDesktopLinuxEngine"));

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("docker daemon is not reachable").And.Contain("Docker Desktop").And.Contain("dockerDesktopLinuxEngine");
        rig.Daemon.Probed.Should().Equal(Rig.DockerPath);
        rig.Dialogs.ConsentRequests.Should().BeEmpty();
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task MissingCredentialRefusesNamingTheCredentialWindowWithoutAskingForApproval()
    {
        using var rig = new Rig(withCredential: false);

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("No credential is stored").And.Contain(DockerBuildCommand.CredentialsCommand);
        rig.Dialogs.ConsentRequests.Should().BeEmpty();
        rig.CredentialWindow.Opened.Should().BeEmpty();
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task DeclinedApprovalRefusesWithoutDecryptingOrBuilding()
    {
        using var rig = new Rig();
        rig.Dialogs.ApproveConsent = false;

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("was not approved");
        rig.Dialogs.ConsentRequests.Should().ContainSingle();
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task ApprovalWindowNamesTheFeedAndTheRequester()
    {
        using var rig = new Rig();

        await rig.RunAsync("path=service", "tag=svc:local");

        var request = rig.Dialogs.ConsentRequests.Should().ContainSingle().Subject;
        request.Service.Should().Be(CredentialService.NuGetFeed);
        request.UserName.Should().Be(StoreFeederFeed.Url);
        request.Requester.ProcessName.Should().Be("agent.exe");
        request.Requester.WorkingDirectory.Should().Be("C:/work");
    }

    [Fact]
    public async Task NoDesktopRefusesWithInstructionsAndOpensNoWindow()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("grant=<key>");
        rig.Dialogs.ConsentRequests.Should().BeEmpty();
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task NewApprovalPrintsAGrantKeyThatSkipsTheWindowNextTime()
    {
        using var rig = new Rig();

        await rig.RunAsync("path=service", "tag=svc:local");

        var grantLine = rig.Error.ToString().Split(Environment.NewLine).Single(line => line.StartsWith("Grant: ", StringComparison.Ordinal));
        var key = grantLine.Split(' ')[1];

        using var second = new Rig();
        second.Store.Grant(CredentialService.NuGetFeed, StoreFeederFeed.Url, GrantKeys.Hash(key), DateTime.UtcNow.AddHours(1));
        second.Dialogs.CanShowWindows = false;

        var exit = await second.RunAsync("path=service", "tag=svc:local", $"grant={key}");

        exit.Should().Be(0);
        second.Dialogs.ConsentRequests.Should().BeEmpty();
        second.Runner.Calls.Should().ContainSingle();
        second.Error.ToString().Should().NotContain("Grant: ");
    }

    [Fact]
    public async Task AGrantForATokenServiceDoesNotOpenTheFeed()
    {
        using var rig = new Rig();
        var key = GrantKeys.New();
        rig.Store.Grant(CredentialService.Service, StoreFeederFeed.Url, GrantKeys.Hash(key), DateTime.UtcNow.AddHours(1));
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.RunAsync("path=service", "tag=svc:local", "--grant", key);

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.AssertNothingBuilt();
    }

    [Fact]
    public async Task DockerFailingToStartIsReportedWithItsCause()
    {
        using var rig = new Rig();
        rig.Runner.Throws = Rig.StartFailure();

        var exit = await rig.RunAsync("path=service", "tag=svc:local");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Error.ToString().Should().Contain("could not be started").And.Contain("cannot find the file");
        rig.AssertNoSecretAnywhere();
    }

    [Fact]
    public async Task InvalidArgumentsReportEveryProblemAndTouchNothing()
    {
        using var rig = new Rig();

        var exit = await rig.RunAsync("dockerfile=missing.Dockerfile", $"pat={Rig.FakeToken}");

        exit.Should().Be(DockerBuildExitCodes.InvalidArguments);
        var error = rig.Error.ToString();
        error.Should().Contain("path:").And.Contain("tag:").And.Contain("dockerfile:").And.Contain("pat:");
        rig.Locator.Calls.Should().Be(0);
        rig.Dialogs.ConsentRequests.Should().BeEmpty();
        rig.AssertNothingBuilt();
        rig.AssertNoSecretAnywhere();
    }

    [Fact]
    public async Task HelpPrintsTheHelpText()
    {
        using var rig = new Rig();

        (await rig.RunAsync("help")).Should().Be(0);

        rig.Output.ToString().Should().Contain("HELP TEXT");
        rig.Locator.Calls.Should().Be(0);
    }

    [Fact]
    public async Task CredentialsOpensTheWindowAfterWindowsHello()
    {
        using var rig = new Rig();

        var exit = await rig.RunAsync("credentials");

        exit.Should().Be(0);
        rig.Dialogs.IdentityPrompts.Should().Be(1);
        rig.CredentialWindow.Opened.Should().Equal(StoreFeederFeed.Url);
        rig.Output.ToString().Should().Contain("Credential saved.");
        rig.Locator.Calls.Should().Be(0);
    }

    [Fact]
    public async Task CredentialsDeclinedAtWindowsHelloOpensNothing()
    {
        using var rig = new Rig();
        rig.Dialogs.ConfirmIdentity = false;

        var exit = await rig.RunAsync("credentials");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.CredentialWindow.Opened.Should().BeEmpty();
    }

    [Fact]
    public async Task CredentialsWithNoDesktopRefusesWithoutPrompting()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.RunAsync("credentials");

        exit.Should().Be(DockerBuildExitCodes.Refused);
        rig.Dialogs.IdentityPrompts.Should().Be(0);
        rig.CredentialWindow.Opened.Should().BeEmpty();
    }

    [Fact]
    public void BuildArgumentsCarryFlagsAndPutTheContextLast()
    {
        var arguments = DockerBuildCommand.BuildArguments(new BuildRequest(@"C:\ctx", @"C:\ctx\Dockerfile.ci", "svc:1", Pull: true, NoCache: true, OutFile: null, GrantKey: ""));

        arguments.Should().Equal(
            "build",
            "--file", @"C:\ctx\Dockerfile.ci",
            "--tag", "svc:1",
            "--build-arg", StoreFeederFeed.UserNameBuildArg,
            "--build-arg", StoreFeederFeed.TokenBuildArg,
            "--progress", "plain",
            "--pull",
            "--no-cache",
            @"C:\ctx");
        arguments.Should().NotContain(argument => argument == "push" || argument == "run");
    }
}
