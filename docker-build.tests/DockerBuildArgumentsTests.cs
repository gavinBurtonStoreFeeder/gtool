namespace Gavin.Plugins.DockerBuild.Tests;

public sealed class DockerBuildArgumentsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gavin-docker-args-" + Guid.NewGuid().ToString("N"));

    public DockerBuildArgumentsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "svc", "build"));
        File.WriteAllText(Path.Combine(_root, "svc", "Dockerfile"), "FROM scratch");
        File.WriteAllText(Path.Combine(_root, "svc", "build", "Dockerfile.ci"), "FROM scratch");
    }

    private PathProbe Paths => new(_root, Directory.Exists, File.Exists);

    private DockerBuildArguments Parse(params string[] args) => DockerBuildArguments.Parse(args, Paths);

    private IReadOnlyList<Gavin.Credentials.FieldProblem> Problems(params string[] args) =>
        Parse(args).Should().BeOfType<DockerBuildArguments.Rejected>().Subject.Problems;

    [Fact]
    public void FullArgumentSetResolvesAgainstTheWorkingDirectory()
    {
        var request = Parse("path=svc", "tag=svc:local", "dockerfile=build/Dockerfile.ci", "--pull", "--no-cache", "--out=log.txt", "--grant", "K1")
            .Should().BeOfType<DockerBuildArguments.Build>().Subject.Request;

        request.Should().Be(new BuildRequest(
            Path.Combine(_root, "svc"),
            Path.Combine(_root, "svc", "build", "Dockerfile.ci"),
            "svc:local",
            Pull: true,
            NoCache: true,
            OutFile: Path.Combine(_root, "log.txt"),
            GrantKey: "K1"));
    }

    [Fact]
    public void DockerfileDefaultsToTheOneInTheContextAndFlagsDefaultOff()
    {
        var request = Parse("path=svc", "tag=t", "--out", "o.log", "grant=K2").Should().BeOfType<DockerBuildArguments.Build>().Subject.Request;

        request.DockerfilePath.Should().Be(Path.Combine(_root, "svc", "Dockerfile"));
        request.Pull.Should().BeFalse();
        request.NoCache.Should().BeFalse();
        request.OutFile.Should().Be(Path.Combine(_root, "o.log"));
        request.GrantKey.Should().Be("K2");
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public void HelpWords(string word) => Parse(word).Should().BeOfType<DockerBuildArguments.ShowHelp>();

    [Fact]
    public void NoArgumentsShowsHelp() => Parse().Should().BeOfType<DockerBuildArguments.ShowHelp>();

    [Fact]
    public void CredentialsAlone() => Parse("credentials").Should().BeOfType<DockerBuildArguments.EditCredentials>();

    [Fact]
    public void CredentialsWithOtherArgumentsIsRefused() =>
        Problems("credentials", "path=svc", "tag=t").Should().Contain(problem => problem.Field == "credentials");

    [Fact]
    public void EveryProblemIsCollectedTogether()
    {
        var problems = Problems("path=nope", "tag=", "--out", "missing-folder/x.log", "colour=blue", "--out=again.log");

        problems.Select(problem => problem.Field).Should().Contain(["path", "tag", "out", "colour"]);
        problems.Should().Contain(problem => problem.Field == "out" && problem.Message.Contains("more than once"));
    }

    [Theory]
    [InlineData("pat")]
    [InlineData("token")]
    [InlineData("GitHub_PersonalAccessToken")]
    [InlineData("GitHub_Username")]
    [InlineData("password")]
    [InlineData("user")]
    public void ACredentialIsNeverTakenFromAnArgumentAndItsValueIsNeverEchoed(string name)
    {
        var problem = Problems("path=svc", "tag=t", $"{name}=secret-value-8812").Should().ContainSingle().Subject;

        problem.Field.Should().Be(name);
        problem.Message.Should().Contain("never taken from an argument").And.NotContain("secret-value-8812");
    }

    [Fact]
    public void AnUnknownBareWordIsNotEchoed()
    {
        var problem = Problems("path=svc", "tag=t", "ghp_looksLikeAToken").Should().ContainSingle().Subject;

        problem.Message.Should().NotContain("ghp_looksLikeAToken").And.Contain("Argument 3");
    }

    [Fact]
    public void AnUnknownNamedArgumentEchoesOnlyItsName() =>
        Problems("path=svc", "tag=t", "colour=hidden-value").Single().Message.Should().Contain("colour=").And.NotContain("hidden-value");

    [Theory]
    [InlineData("tag=--push")]
    [InlineData("tag=has space")]
    public void ATagThatCouldBeReadAsAFlagIsRefused(string tag) =>
        Problems("path=svc", tag).Should().ContainSingle().Which.Field.Should().Be("tag");

    [Fact]
    public void AMissingDockerfileIsRefused() =>
        Problems("path=svc", "tag=t", "dockerfile=Nope").Should().ContainSingle().Which.Message.Should().Contain(Path.Combine(_root, "svc", "Nope"));

    [Fact]
    public void ADanglingOutOrGrantIsRefused() =>
        Problems("path=svc", "tag=t", "--grant").Should().ContainSingle().Which.Field.Should().Be("grant");

    [Fact]
    public void OutNamingAFolderIsRefused() =>
        Problems("path=svc", "tag=t", "--out", "svc").Should().ContainSingle().Which.Field.Should().Be("out");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"docker-build argument tests could not delete {_root}: {exception.Message}");
        }
    }
}
