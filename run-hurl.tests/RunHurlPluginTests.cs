using FluentAssertions;
using Gavin.Plugins.RunHurl;
using Xunit;

namespace RunHurl.Tests;

public sealed class RunHurlPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "run-hurl-tests", Guid.NewGuid().ToString("N"));
    private readonly string _suite;
    private readonly string _logs;

    public RunHurlPluginTests()
    {
        _suite = Path.Combine(_root, "suite");
        _logs = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_suite);
        File.WriteAllText(Path.Combine(_suite, "AC01.hurl"), "GET {{baseUrl}}/x\n");
        File.WriteAllText(Path.Combine(_suite, "AC02.hurl"), "GET {{baseUrl}}/y\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string[] Args(params string[] extra) =>
    [
        "baseurl=https://localhost:1",
        "user=alice",
        $"glob={_suite.Replace('\\', '/')}/*.hurl",
        "--output", _logs,
        .. extra,
    ];

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(1)]
    public async Task AFailedTokenRequestStopsTheRunBeforeAnyHurlFile(int exitCode)
    {
        var runner = new FakeRunner { GetTokenExitCode = exitCode, GetTokenOutput = "refused" };

        var exit = await new RunHurlPlugin(runner, new HealthyHandler()).RunAsync(Args());

        exit.Should().Be(2);
        runner.HurlFileRuns.Should().BeEmpty();
        File.Exists(Path.Combine(_logs, "vars.env")).Should().BeFalse();
        File.ReadAllText(Path.Combine(_logs, "token-acquire.txt")).Should().Be("refused");
    }

    [Fact]
    public async Task GetTokenThatCannotStartStopsTheRunBeforeAnyHurlFile()
    {
        var runner = new FakeRunner { GetTokenExitCode = ProcessRun.NotStartedExitCode };

        var exit = await new RunHurlPlugin(runner, new HealthyHandler()).RunAsync(Args());

        exit.Should().Be(2);
        runner.HurlFileRuns.Should().BeEmpty();
        File.ReadAllText(Path.Combine(_logs, "token-acquire.txt")).Should().StartWith("could not start get-token");
    }

    [Fact]
    public async Task ATokenRunsEveryFileWithTheVariablesFileAndRemovesIt()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0, TokenToWrite = "eyJtoken" };

        var exit = await new RunHurlPlugin(runner, new HealthyHandler()).RunAsync(Args());

        exit.Should().Be(0);
        runner.HurlFileRuns.Select(call => Path.GetFileName(call.Arguments[^1])).Should().Equal("AC01.hurl", "AC02.hurl");
        runner.HurlFileRuns.Should().AllSatisfy(call => call.Arguments.Should().Contain(Path.Combine(_logs, "vars.env")));
        File.Exists(Path.Combine(_logs, "vars.env")).Should().BeFalse();
        File.Exists(Path.Combine(_logs, "token.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task TheTokenIsAcquiredThroughGetTokenWithTheGrantPersonaAndFiles()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0, TokenToWrite = "eyJtoken" };

        await new RunHurlPlugin(runner, new HealthyHandler()).RunAsync(Args("grant=K9"));

        var call = runner.GetTokenCall;
        call.FileName.Should().Be("get-token");
        call.Arguments.Should().StartWith(["sfclassic-service-token", "user=alice", "grant=K9", "agent=run-hurl"]);
        call.Arguments.Should().Contain(argument => argument.StartsWith("reason=Run 2 hurl files as alice") && argument.EndsWith(": AC01.hurl, AC02.hurl"));
        call.Arguments.Should().EndWith(["--out", Path.Combine(_logs, "token.txt")]);
        runner.Calls.Should().NotContain(c => c.Arguments.Contains("get-sfclassic-service-token"));
    }

    [Fact]
    public async Task ListOnlyAsksForNoToken()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0, TokenToWrite = "eyJtoken" };

        var exit = await new RunHurlPlugin(runner, new HealthyHandler()).RunAsync(Args("--list"));

        exit.Should().Be(0);
        runner.Calls.Should().NotContain(c => c.FileName == SfClassicTokenAcquirer.Executable);
    }

    [Fact]
    public void HelpNamesTheNewCommand()
    {
        var help = new RunHurlPlugin().HelpText;

        help.Should().Contain("get-token sfclassic-service-token list")
            .And.Contain("get-token sfclassic-service-token user=<user>")
            .And.NotContain("gavin get-sfclassic-service-token");
    }
}
