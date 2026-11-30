using FluentAssertions;
using Gavin.Plugins.RunHurl;
using Xunit;

namespace RunHurl.Tests;

public sealed class SfClassicTokenAcquirerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "run-hurl-tests", Guid.NewGuid().ToString("N"));
    private readonly string _tokenFile;

    public SfClassicTokenAcquirerTests()
    {
        Directory.CreateDirectory(_dir);
        _tokenFile = Path.Combine(_dir, "token.txt");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static TokenRequest Request(string grant = "", params string[] files) =>
        new("alice", grant, "a/*.hurl", files.Length == 0 ? ["a/1.hurl", "a/2.hurl"] : files);

    [Fact]
    public void CommandLineNamesTheServiceTheAgentAndTheReasonAndPassesTheGrantThrough()
    {
        SfClassicTokenAcquirer.CommandArguments(Request("K9"), "t.txt").Should().Equal(
            "sfclassic-service-token",
            "user=alice",
            "grant=K9",
            "agent=run-hurl",
            "reason=Run 2 hurl files as alice, matched by 'a/*.hurl': a/1.hurl, a/2.hurl",
            "--out",
            "t.txt");
    }

    [Fact]
    public void NoGrantMeansNoGrantArgument()
    {
        SfClassicTokenAcquirer.CommandArguments(Request(), "t.txt")
            .Should().NotContain(argument => argument.StartsWith("grant="));
    }

    [Fact]
    public void TheExecutableIsGetToken()
    {
        SfClassicTokenAcquirer.Executable.Should().Be("get-token");
        SfClassicTokenAcquirer.ListCommand.Should().Be("get-token sfclassic-service-token list");
    }

    [Fact]
    public void ReasonNamesOneFileInTheSingular()
    {
        SfClassicTokenAcquirer.Reason(Request("", "only.hurl"))
            .Should().Be("Run 1 hurl file as alice, matched by 'a/*.hurl': only.hurl");
    }

    [Fact]
    public void ReasonNamesAtMostTheCapAndCountsTheRest()
    {
        var files = Enumerable.Range(1, SfClassicTokenAcquirer.MaxFilesNamedInReason + 3).Select(i => $"f{i}.hurl").ToArray();

        var reason = SfClassicTokenAcquirer.Reason(Request("", files));

        reason.Should().StartWith($"Run {files.Length} hurl files as alice")
            .And.Contain($"f{SfClassicTokenAcquirer.MaxFilesNamedInReason}.hurl")
            .And.NotContain($"f{SfClassicTokenAcquirer.MaxFilesNamedInReason + 1}.hurl")
            .And.EndWith(", and 3 more");
    }

    [Fact]
    public async Task AnIssuedTokenIsReadTrimmedAndItsFileDeleted()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0, TokenToWrite = "eyJtoken\r\n", GetTokenOutput = "Token written to x\nGrant: KEY1 for 'alice' on sfclassic-service, valid until 10:00. Pass grant=KEY1\n" };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeTrue();
        result.Token.Should().Be("eyJtoken");
        result.GrantLines.Should().Equal("Grant: KEY1 for 'alice' on sfclassic-service, valid until 10:00. Pass grant=KEY1");
        File.Exists(_tokenFile).Should().BeFalse();
        runner.Calls.Should().ContainSingle().Which.FileName.Should().Be("get-token");
    }

    [Theory]
    [InlineData(1, "token endpoint refused")]
    [InlineData(2, "bad usage")]
    [InlineData(3, "denied")]
    [InlineData(4, "answered with a message")]
    [InlineData(5, "Windows Hello was not verified")]
    [InlineData(6, "persona is not stored")]
    [InlineData(42, "does not document")]
    public async Task ANonZeroExitIsRefusedWithItsCodeAndMeaning(int exitCode, string meaning)
    {
        var runner = new FakeRunner { GetTokenExitCode = exitCode, GetTokenOutput = "stderr from get-token" };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeFalse();
        result.Token.Should().BeEmpty();
        result.Failure.Should().Contain($"exited {exitCode}").And.Contain(meaning);
        result.Output.Should().Be("stderr from get-token");
    }

    [Fact]
    public async Task GetTokenThatCannotStartIsRefusedWithTheCause()
    {
        var runner = new FakeRunner { GetTokenExitCode = ProcessRun.NotStartedExitCode };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeFalse();
        result.Failure.Should().Contain($"exited {ProcessRun.NotStartedExitCode}").And.Contain("could not be started");
        result.Output.Should().Contain("could not start get-token").And.Contain("cannot find the file");
    }

    [Fact]
    public async Task ANonZeroExitDeletesAnyTokenFileLeftBehind()
    {
        var runner = new FakeRunner { GetTokenExitCode = 1, TokenToWrite = "partial" };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeFalse();
        File.Exists(_tokenFile).Should().BeFalse();
    }

    [Fact]
    public async Task ExitZeroWithNoTokenFileIsRefused()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0 };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeFalse();
        result.Failure.Should().Contain("wrote no token file");
    }

    [Fact]
    public async Task ExitZeroWithAnEmptyTokenFileIsRefused()
    {
        var runner = new FakeRunner { GetTokenExitCode = 0, TokenToWrite = "  \n" };

        var result = await new SfClassicTokenAcquirer(runner).AcquireAsync(Request(), _dir, _tokenFile);

        result.IsAcquired.Should().BeFalse();
        result.Failure.Should().Contain("was empty");
    }
}
