using System.Net;
using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Plugins.BetterAuthSignIn.Tests;

[Collection("Console")]
public sealed class BetterAuthSignInPluginTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("betterauth-tests").FullName;
    private readonly TextWriter _originalOut = Console.Out;
    private readonly TextWriter _originalError = Console.Error;
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    public BetterAuthSignInPluginTests()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    public void Dispose()
    {
        Console.SetOut(_originalOut);
        Console.SetError(_originalError);
        Directory.Delete(_folder, recursive: true);
    }

    private static readonly Dictionary<string, Persona> Personas = new()
    {
        ["kaaj-multi-admin"] = new Persona { Email = "kaaj@example.com", Password = "hunter2-password" },
        ["no-password"] = new Persona { Email = "nopass@example.com", Password = "" },
    };

    private string Write(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string[] Args(string secretFile, params string[] extra) =>
        new[] { "client_id=app-client", $"client_secret_file={secretFile}", "redirect_uri=http://localhost:5999/callback", "--out", Path.Combine(_folder, "token.txt") }
            .Concat(extra).ToArray();

    private BetterAuthSignInPlugin Plugin(FakeIdentityProvider provider) => new(() => Personas, () => provider);

    private string AllOutput => _out + _error.ToString();

    [Fact]
    public async Task SuccessWritesOnlyTheTokenAndReportsThePath()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt-xyz");
        var secret = Write("secret.txt", "very-secret-value");

        var exit = await Plugin(provider).RunAsync(Args(secret, "user=kaaj-multi-admin"));

        exit.Should().Be(0);
        File.ReadAllText(Path.Combine(_folder, "token.txt")).Should().Be("jwt-xyz");
        _out.ToString().Should().Contain("Token written to").And.NotContain("jwt-xyz");
        AllOutput.Should().NotContain("hunter2-password").And.NotContain("very-secret-value").And.NotContain(FakeIdentityProvider.COOKIE);
    }

    [Fact]
    public async Task ClaimsAreDecodedWhenAsked()
    {
        var payload = Convert.ToBase64String("{\"sub\":\"user-1\"}"u8.ToArray()).TrimEnd('=');
        var token = $"h.{payload}.sig";
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued(token);

        var exit = await Plugin(provider).RunAsync(Args(Write("secret.txt", "s"), "user=kaaj-multi-admin", "--claims"));

        exit.Should().Be(0);
        _out.ToString().Should().Contain("\"sub\": \"user-1\"").And.NotContain("sig");
    }

    [Fact]
    public async Task AnUnparseableProviderBodyIsReportedOnStderr()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false)
            .On("/oauth2/token", _ => FakeIdentityProvider.Json(HttpStatusCode.OK, "<html>bad gateway</html>"));

        await Plugin(provider).RunAsync(Args(Write("secret.txt", "s"), "user=kaaj-multi-admin"));

        _error.ToString().Should().Contain("Warning: the identity provider's response is not valid JSON");
    }

    [Fact]
    public async Task UndecodableClaimsAreReportedWithTheCause()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("h.!!!.sig");

        var exit = await Plugin(provider).RunAsync(Args(Write("secret.txt", "s"), "user=kaaj-multi-admin", "--claims"));

        exit.Should().Be(0);
        _error.ToString().Should().Contain("Warning: The access token has three parts but its payload cannot be decoded:");
    }

    [Fact]
    public async Task JsonSecretFileSuppliesTheSecretAndClientId()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt");
        var secret = Write("secret.json", "{\"clientId\":\"app-client\",\"secret\":\"json-secret\"}");

        var exit = await Plugin(provider).RunAsync(new[] { $"client_secret_file={secret}", "redirect_uri=http://localhost:5999/callback", "--out", Path.Combine(_folder, "token.txt"), "email=KAAJ@example.com" });

        exit.Should().Be(0);
        RedirectReader.ParseQuery(provider.Single("/oauth2/token").Body)["client_secret"].Should().Be("json-secret");
    }

    [Fact]
    public async Task ConsentRefusalExitsOneNamingTheStepAndBetterAuthsWords()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToConsent()
            .On("/oauth2/consent", _ => FakeIdentityProvider.Json(HttpStatusCode.Forbidden, "{\"error\":\"access_denied\",\"error_description\":\"This app belongs to another StoreFeeder account.\"}"));

        var exit = await Plugin(provider).RunAsync(Args(Write("secret.txt", "very-secret-value"), "user=kaaj-multi-admin"));

        exit.Should().Be(1);
        _error.ToString().Should().Contain("consent").And.Contain("access_denied").And.Contain("This app belongs to another StoreFeeder account.");
        File.Exists(Path.Combine(_folder, "token.txt")).Should().BeFalse();
        AllOutput.Should().NotContain("hunter2-password").And.NotContain("very-secret-value");
    }

    [Fact]
    public async Task MfaExitsOne()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => FakeIdentityProvider.Json(HttpStatusCode.OK, "{\"twoFactorRedirect\":true}"));

        var exit = await Plugin(provider).RunAsync(Args(Write("secret.txt", "s"), "user=kaaj-multi-admin"));

        exit.Should().Be(1);
        _error.ToString().Should().Contain("mfa_required");
    }

    [Fact]
    public async Task UnknownPersonaExitsTwoWithNoRequestMade()
    {
        var provider = new FakeIdentityProvider();

        var exit = await Plugin(provider).RunAsync(Args(Write("secret.txt", "s"), "user=nobody"));

        exit.Should().Be(2);
        provider.Requests.Should().BeEmpty();
        _error.ToString().Should().Contain("No user 'nobody'");
    }

    [Fact]
    public async Task PersonaWithNoPasswordExitsTwo()
    {
        var exit = await Plugin(new FakeIdentityProvider()).RunAsync(Args(Write("secret.txt", "s"), "user=no-password"));

        exit.Should().Be(2);
    }

    [Fact]
    public async Task MissingArgumentsExitTwo()
    {
        var exit = await Plugin(new FakeIdentityProvider()).RunAsync(new[] { "user=kaaj-multi-admin" });

        exit.Should().Be(2);
        _error.ToString().Should().Contain("client_secret_file= is required").And.Contain("--out");
    }

    [Fact]
    public async Task MissingSecretFileExitsTwo()
    {
        var exit = await Plugin(new FakeIdentityProvider()).RunAsync(Args(Path.Combine(_folder, "absent.txt"), "user=kaaj-multi-admin"));

        exit.Should().Be(2);
    }

    [Fact]
    public async Task MismatchedClientIdExitsTwo()
    {
        var secret = Write("secret.json", "{\"clientId\":\"other-client\",\"secret\":\"s\"}");

        var exit = await Plugin(new FakeIdentityProvider()).RunAsync(Args(secret, "user=kaaj-multi-admin"));

        exit.Should().Be(2);
        _error.ToString().Should().Contain("does not match");
    }

    [Fact]
    public async Task NoClientIdAnywhereExitsTwo()
    {
        var secret = Write("secret.txt", "s");

        var exit = await Plugin(new FakeIdentityProvider()).RunAsync(new[] { $"client_secret_file={secret}", "redirect_uri=http://localhost:5999/callback", "--out", Path.Combine(_folder, "t.txt"), "user=kaaj-multi-admin" });

        exit.Should().Be(2);
    }

    [Fact]
    public async Task HelpDocumentsEveryArgumentAndExitCode()
    {
        var plugin = Plugin(new FakeIdentityProvider());

        var exit = await plugin.RunAsync(new[] { "help" });

        exit.Should().Be(0);
        foreach (var token in new[] { "user=", "email=", "client_id=", "client_secret_file=", "redirect_uri=", "resource=", "scope=", "authority=", "--out", "--claims", "0  ", "1  ", "2  " })
            plugin.HelpText.Should().Contain(token);
    }
}

[CollectionDefinition("Console", DisableParallelization = true)]
public sealed class ConsoleCollection;
