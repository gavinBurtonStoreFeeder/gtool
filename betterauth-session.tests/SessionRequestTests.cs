using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.BetterAuthSession.Tests;

public class SessionRequestTests
{
    [Fact]
    public void All_three_arguments_make_a_run()
    {
        var request = SessionRequest.Parse(["user=kaaj-multi-admin", "base=http://localhost:3021/", "--out", "c:/tmp/c.txt"]);

        request.Kind.Should().Be(SessionRequestKind.Run);
        request.User.Should().Be("kaaj-multi-admin");
        request.BaseUrl.Should().Be("http://localhost:3021");
        request.OutPath.Should().Be("c:/tmp/c.txt");
    }

    [Fact]
    public void Out_is_also_accepted_with_an_equals_sign()
    {
        SessionRequest.Parse(["user=a", "base=https://login-dev.storefeeder.com", "--out=x.txt"]).OutPath.Should().Be("x.txt");
    }

    [Theory]
    [InlineData]
    [InlineData("help")]
    [InlineData("--help")]
    public void Help_or_nothing_shows_help(params string[] args)
    {
        SessionRequest.Parse(args).Kind.Should().Be(SessionRequestKind.ShowHelp);
    }

    [Fact]
    public void Every_missing_argument_is_reported_together()
    {
        var request = SessionRequest.Parse(["--verbose"]);

        request.Kind.Should().Be(SessionRequestKind.Rejected);
        request.Problems.Should().HaveCount(4);
        request.Problems.Should().Contain(p => p.Contains("'--verbose'"));
        request.Problems.Should().Contain(p => p.StartsWith("user="));
        request.Problems.Should().Contain(p => p.StartsWith("base="));
        request.Problems.Should().Contain(p => p.StartsWith("--out <file> is required"));
    }

    [Fact]
    public void Out_with_nothing_after_it_is_reported_once()
    {
        var request = SessionRequest.Parse(["user=a", "base=http://localhost:3021", "--out"]);

        request.Problems.Should().ContainSingle().Which.Should().Contain("no file after it");
    }

    [Theory]
    [InlineData("localhost:3021")]
    [InlineData("ftp://localhost")]
    [InlineData("not a url")]
    public void A_base_that_is_not_an_http_url_is_refused(string baseUrl)
    {
        var request = SessionRequest.Parse(["user=a", $"base={baseUrl}", "--out", "x"]);

        request.Kind.Should().Be(SessionRequestKind.Rejected);
        request.Problems.Should().ContainSingle().Which.Should().Contain("absolute http or https url");
    }

    [Fact]
    public void A_base_ending_in_api_auth_is_refused_with_the_origin_to_use()
    {
        var request = SessionRequest.Parse(["user=a", "base=http://localhost:3021/api/auth/", "--out", "x"]);

        request.Problems.Should().ContainSingle().Which.Should().Contain("base=http://localhost:3021.");
    }
}
