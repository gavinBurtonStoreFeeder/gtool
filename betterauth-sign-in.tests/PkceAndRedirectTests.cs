using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.BetterAuthSignIn.Tests;

public class PkceAndRedirectTests
{
    private static readonly Uri Authority = new("http://localhost:3000/api/auth");

    [Fact]
    public void ChallengeIsTheUnpaddedBase64UrlSha256OfTheVerifier()
    {
        var pair = Pkce.FromVerifier("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");

        pair.Challenge.Should().Be("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
    }

    [Fact]
    public void GeneratedVerifierIsLongEnoughAndUrlSafe()
    {
        var pair = Pkce.Generate();

        pair.Verifier.Length.Should().BeInRange(43, 128);
        pair.Verifier.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        pair.Challenge.Should().Be(Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(pair.Verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
    }

    [Fact]
    public void TwoGeneratedPairsDiffer()
    {
        Pkce.Generate().Verifier.Should().NotBe(Pkce.Generate().Verifier);
        Pkce.RandomState().Should().NotBe(Pkce.RandomState());
    }

    [Fact]
    public void UrlIsReadFromTheJsonBody()
    {
        var url = RedirectReader.ReadUrl(null, "{\"url\":\"http://localhost:5999/callback?code=c&state=s\",\"redirect\":true}", Authority);

        url.Should().Be(new Uri("http://localhost:5999/callback?code=c&state=s"));
    }

    [Fact]
    public void UrlIsReadFromTheLocationHeader()
    {
        var url = RedirectReader.ReadUrl("http://localhost:5999/callback?code=c&state=s", "", Authority);

        url!.Host.Should().Be("localhost");
        url.Port.Should().Be(5999);
    }

    [Fact]
    public void LocationHeaderWinsOverTheBody()
    {
        var url = RedirectReader.ReadUrl("http://a.test/one", "{\"url\":\"http://b.test/two\"}", Authority);

        url!.Host.Should().Be("a.test");
    }

    [Fact]
    public void ARelativeLocationIsResolvedAgainstTheAuthority()
    {
        var url = RedirectReader.ReadUrl("/consent?client_id=app", "", Authority);

        url.Should().Be(new Uri("http://localhost:3000/consent?client_id=app"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"other\":1}")]
    public void NoUrlWhenNeitherSourceCarriesOne(string body)
    {
        RedirectReader.ReadUrl(null, body, Authority).Should().BeNull();
    }

    [Fact]
    public void CodeAndStateAreReadFromTheRedirect()
    {
        var parameters = RedirectReader.ReadParameters(new Uri("http://localhost:5999/callback?code=abc%2B123&state=st%20ate"));

        parameters.Code.Should().Be("abc+123");
        parameters.State.Should().Be("st ate");
        parameters.IsRefusal.Should().BeFalse();
    }

    [Fact]
    public void ErrorOnTheRedirectIsARefusal()
    {
        var parameters = RedirectReader.ReadParameters(new Uri("http://localhost:5999/callback?error=access_denied&error_description=No+way&state=s"));

        parameters.IsRefusal.Should().BeTrue();
        parameters.Error.Should().Be("access_denied");
        parameters.ErrorDescription.Should().Be("No way");
    }

    [Fact]
    public void ProviderErrorReadsErrorAndDescription()
    {
        var error = RedirectReader.ReadError("{\"error\":\"access_denied\",\"error_description\":\"This app belongs to another StoreFeeder account.\"}");

        error.Error.Should().Be("access_denied");
        error.Description.Should().Be("This app belongs to another StoreFeeder account.");
    }

    [Fact]
    public void ProviderErrorFallsBackToCodeAndMessage()
    {
        var error = RedirectReader.ReadError("{\"code\":\"INVALID_EMAIL_OR_PASSWORD\",\"message\":\"Invalid email or password\"}");

        error.Error.Should().Be("INVALID_EMAIL_OR_PASSWORD");
        error.Description.Should().Be("Invalid email or password");
    }

    [Fact]
    public void AnUnreadableBodyEstablishesNoError()
    {
        RedirectReader.ReadError("<html>").IsEstablished.Should().BeFalse();
    }

    [Fact]
    public void ClaimsAreDecodedFromTheTokenPayload()
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"sub\":\"u1\",\"aud\":\"api\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var claims = JwtClaims.ReadPayload($"header.{payload}.signature-never-printed").Should().BeOfType<ClaimsRead.Decoded>().Subject.Json;

        claims.Should().Contain("\"sub\": \"u1\"").And.Contain("\"aud\": \"api\"").And.NotContain("signature");
    }

    [Fact]
    public void NoClaimsFromATokenThatIsNotAJwt()
    {
        JwtClaims.ReadPayload("opaque-token").Should().BeOfType<ClaimsRead.NotDecoded>().Which.Reason.Should().Contain("not a JWT");
    }

    [Theory]
    [InlineData("a.!!!.c")]
    [InlineData("a.bm90LWpzb24.c")]
    public void AnUndecodablePayloadIsReportedWithItsCause(string token)
    {
        var reason = JwtClaims.ReadPayload(token).Should().BeOfType<ClaimsRead.NotDecoded>().Which.Reason;

        reason.Should().Contain("cannot be decoded:").And.NotContain("not a JWT");
    }

    [Fact]
    public void BareSecretFileIsReadAsTheSecret()
    {
        ClientSecretRead.Parse("  s3cret\n").Should().Be(new ClientSecretRead.Read(null, "s3cret"));
    }

    [Fact]
    public void JsonSecretFileCarriesClientIdAndSecret()
    {
        ClientSecretRead.Parse("{\"clientId\":\"abc\",\"secret\":\"s3cret\"}").Should().Be(new ClientSecretRead.Read("abc", "s3cret"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"clientId\":\"abc\"}")]
    [InlineData("{broken")]
    public void UnusableSecretFilesAreReportedAsUnreadable(string content)
    {
        ClientSecretRead.Parse(content).Should().BeOfType<ClientSecretRead.Unreadable>();
    }

    [Fact]
    public void InvalidJsonSecretFileReportsWhereItBroke()
    {
        var reason = ClientSecretRead.Parse("{\"secret\":\"s\",}").Should().BeOfType<ClientSecretRead.Unreadable>().Which.Reason;

        reason.Should().Contain("not valid JSON:").And.Contain("Position");
    }

    [Fact]
    public void DefaultsApplyWhenOptionalArgumentsAreOmitted()
    {
        var parsed = ParsedArguments.Parse(["user=kaaj", "client_id=c", "client_secret_file=s.txt", "redirect_uri=http://localhost:5999/cb", "--out", "t.txt"]);

        var arguments = parsed.Should().BeOfType<ParsedArguments.Valid>().Subject.Arguments;
        arguments.Scope.Should().Be("openid profile email offline_access");
        arguments.Authority.Should().Be(new Uri("http://localhost:3000/api/auth"));
        arguments.Resource.Should().BeNull();
        arguments.PrintClaims.Should().BeFalse();
    }

    [Theory]
    [InlineData("client_secret_file=s.txt", "redirect_uri=http://localhost:5999/cb", "--out", "t.txt")]
    [InlineData("user=a", "email=b", "client_secret_file=s.txt", "redirect_uri=http://localhost:5999/cb", "--out", "t.txt")]
    [InlineData("user=a", "redirect_uri=http://localhost:5999/cb", "--out", "t.txt")]
    [InlineData("user=a", "client_secret_file=s.txt", "--out", "t.txt")]
    [InlineData("user=a", "client_secret_file=s.txt", "redirect_uri=nonsense", "--out", "t.txt")]
    [InlineData("user=a", "client_secret_file=s.txt", "redirect_uri=http://localhost:5999/cb")]
    [InlineData("user=a", "client_secret_file=s.txt", "redirect_uri=http://localhost:5999/cb", "--out", "t.txt", "client_secret=inline")]
    public void BadArgumentsAreInvalid(params string[] args)
    {
        ParsedArguments.Parse(args).Should().BeOfType<ParsedArguments.Invalid>();
    }
}
