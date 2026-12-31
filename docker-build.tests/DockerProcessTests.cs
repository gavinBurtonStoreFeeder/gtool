namespace Gavin.Plugins.DockerBuild.Tests;

public sealed class DockerProcessTests
{
    private const string PathDocker = @"C:\tools\docker.exe";
    private const string UserDocker = @"C:\Users\me\AppData\Local\Programs\DockerDesktop\resources\bin\docker.exe";

    [Fact]
    public void LocatorPrefersPath()
    {
        var locator = new DockerLocator(@"C:\other;C:\tools", @"C:\Users\me\AppData\Local", @"C:\Program Files", path => path is PathDocker or UserDocker);

        locator.Locate().Should().Be(new DockerLocation.Found(PathDocker));
    }

    [Fact]
    public void LocatorFallsBackToTheDockerDesktopUserFolder()
    {
        var locator = new DockerLocator(@"C:\other", @"C:\Users\me\AppData\Local", @"C:\Program Files", path => path == UserDocker);

        locator.Locate().Should().Be(new DockerLocation.Found(UserDocker));
    }

    [Fact]
    public void LocatorReportsEveryPlaceItSearched()
    {
        var locator = new DockerLocator(null, @"C:\Users\me\AppData\Local", @"C:\Program Files", _ => false);

        locator.Locate().Should().BeOfType<DockerLocation.NotInstalled>().Which.Searched
            .Should().Equal(UserDocker, @"C:\Program Files\Docker\Docker\resources\bin\docker.exe");
    }

    [Fact]
    public async Task ProbeOfAnExecutableThatCannotStartIsUnreachableWithTheCause()
    {
        var missing = Path.Combine(Path.GetTempPath(), "no-such-folder-" + Guid.NewGuid().ToString("N"), "docker.exe");

        var probe = await new DockerInfoProbe().ProbeAsync(missing);

        probe.Should().BeOfType<DaemonProbe.Unreachable>().Which.Reason.Should().Contain("could not be started");
    }

    [Fact]
    public async Task RunnerHandsTheEnvironmentToTheChildWithoutPuttingItOnTheCommandLine()
    {
        var lines = new List<string>();
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var exit = await new ProcessDockerRunner().RunAsync(
            cmd,
            ["/c", "echo", $"%{StoreFeederFeed.TokenBuildArg}%", "&", "exit", "5"],
            new Dictionary<string, string> { [StoreFeederFeed.TokenBuildArg] = Rig.FakeToken },
            lines.Add);

        exit.Should().Be(5);
        lines.Should().Contain(line => line.Contains(Rig.FakeToken));
    }

    [Fact]
    public void RedactorMasksEveryFormAndLeavesOtherTextAlone()
    {
        var redactor = new SecretRedactor("user-a", "tok/en+1");

        redactor.Redact("user-a tok/en+1 tok%2Fen%2B1 plain").Should().Be($"{SecretRedactor.Mask} {SecretRedactor.Mask} {SecretRedactor.Mask} plain");
    }

    [Fact]
    public void RedactorWithEmptySecretsChangesNothing() =>
        new SecretRedactor("", "").Redact("nothing to hide").Should().Be("nothing to hide");
}
