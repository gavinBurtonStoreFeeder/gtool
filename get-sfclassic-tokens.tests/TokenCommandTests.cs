using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens.Tests;

public sealed class TokenArgumentsTests
{
    [Fact]
    public void ServiceParsesUserScopeGrantAndOut()
    {
        var parsed = TokenArguments.Parse(["user=alice", "scope=a b", "grant=K1", "--out", "f.txt"], CredentialService.Service);

        parsed.Should().Be(new TokenArguments.Acquire(new Personas(PersonaField.UserName, ["alice"]), "a b", null, "f.txt", "K1"));
    }

    [Fact]
    public void RestParsesEmailEnvAndTheTwoWordGrantForm()
    {
        var parsed = TokenArguments.Parse(["email=a@b.c", "env=dev", "--grant", "K2"], CredentialService.Rest);

        parsed.Should().Be(new TokenArguments.Acquire(new Personas(PersonaField.Email, ["a@b.c"]), null, "dev", null, "K2"));
    }

    [Fact]
    public void ServiceParsesEnv()
    {
        var parsed = TokenArguments.Parse(["user=alice", "env=local"], CredentialService.Service);

        parsed.Should().Be(new TokenArguments.Acquire(new Personas(PersonaField.UserName, ["alice"]), null, "local", null, ""));
    }

    [Fact]
    public void AListIsSplitOnCommasTrimmedAndKeptInOrder()
    {
        var parsed = TokenArguments.Parse(["user=bob, alice", "env=dev"], CredentialService.Service);

        parsed.Should().Be(new TokenArguments.Acquire(new Personas(PersonaField.UserName, ["bob", "alice"]), null, "dev", null, ""));
    }

    [Theory]
    [InlineData("list")]
    [InlineData("LIST")]
    public void ListIsRecognised(string word) =>
        TokenArguments.Parse([word], CredentialService.Service).Should().BeOfType<TokenArguments.ListUsers>();

    [Fact]
    public void UsersAndHelpAreRecognised()
    {
        TokenArguments.Parse(["users"], CredentialService.Rest).Should().BeOfType<TokenArguments.EditUsers>();
        TokenArguments.Parse(["help"], CredentialService.Rest).Should().BeOfType<TokenArguments.ShowHelp>();
    }

    public static TheoryData<string[]> BadArguments => new()
    {
        Array.Empty<string>(),
        new[] { "--out", "x" },
        new[] { "user=a", "scope=" },
        new[] { "user=a", "grant=" },
    };

    [Theory]
    [MemberData(nameof(BadArguments))]
    public void BadArgumentsAreRejected(string[] args) =>
        TokenArguments.Parse(args, CredentialService.Service).Should().BeOfType<TokenArguments.Rejected>();
}

public sealed class ServiceTokenCommandTests
{
    [Fact]
    public async Task ApprovedRequestPostsOnceAndPrintsTheTokenAndAGrantKey()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Be("tok-123");
        rig.Error.ToString().Should().Contain("Grant: ").And.Contain("grant=");
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Handler.Requests.Should().ContainSingle();
        var form = rig.Handler.Requests[0].Form;
        form["username"].Should().Be("alice@example.com");
        form["password"].Should().Be(Rig.ServicePassword);
        form["client_id"].Should().Be("sf.web.c");
        form["scope"].Should().Be("sf.web.api sf.user");
    }

    [Fact]
    public async Task NoEnvPostsToTheDefaultEndpoint()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice"]);

        exit.Should().Be(0);
        rig.Handler.Requests.Should().ContainSingle().Which.Url!.ToString().Should().Be("https://auth.example.com/connect/token");
    }

    [Fact]
    public async Task EnvLocalPostsToTheLocalEndpointWithTheSameForm()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice", "env=local"]);

        exit.Should().Be(0);
        var request = rig.Handler.Requests.Should().ContainSingle().Subject;
        request.Url!.ToString().Should().Be("http://localhost:5000/connect/token");
        request.Form["client_id"].Should().Be("sf.web.c");
        request.Form["scope"].Should().Be("sf.web.api sf.user");
        request.Form.Should().NotContainKey("api_key");
    }

    [Fact]
    public async Task AnUnknownEnvFailsBeforeAnyWindowHttpCallOrDecryption()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice", "env=nope"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("nope").And.Contain("local").And.Contain("dev");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.Handler.Requests.Should().BeEmpty();
        rig.Protector.UnprotectCalls.Should().Be(0);
    }

    [Fact]
    public async Task AnUnknownEnvForAnUnknownUserOpensNoUsersWindow()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=nobody", "env=nope"]);

        exit.Should().Be(1);
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ListShowsTheDefaultEndpointAndTheEnvironments()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["list"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Contain("Default endpoint: https://auth.example.com/connect/token")
            .And.Contain("local: http://localhost:5000/connect/token")
            .And.Contain("dev: https://auth.example.com/connect/token");
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ListWithUnusableSettingsStillListsUsersAndSaysWhyNoEndpointsAreShown()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand(new SettingsLoad<SfClassicServiceAdapterOptions>.Unusable("settings broken")).RunAsync(["list"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Contain("alice: alice@example.com").And.NotContain("Default endpoint");
        rig.Error.ToString().Should().Contain("settings broken");
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task TheGrantKeyIsPrintedOnStderrOnlyAndNeverTheStoredPassword()
    {
        using var rig = new Rig();

        await rig.ServiceCommand().RunAsync(["user=alice"]);

        (rig.Output.ToString() + rig.Error.ToString()).Should().NotContain(Rig.ServicePassword);
    }

    [Fact]
    public async Task ALiveGrantKeySkipsTheWindow()
    {
        using var rig = new Rig();
        await rig.ServiceCommand().RunAsync(["user=alice"]);
        var key = rig.Error.ToString().Split("grant=")[1].Split(' ')[0];

        rig.Output.GetStringBuilder().Clear();
        rig.Error.GetStringBuilder().Clear();
        var exit = await rig.ServiceCommand().RunAsync(["user=alice", $"grant={key}"]);

        exit.Should().Be(0);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task AGrantKeyIssuedForTheRestServiceDoesNotOpenTheServiceCommand()
    {
        using var rig = new Rig();
        await rig.RestCommand().RunAsync(["user=alice"]);
        var key = rig.Error.ToString().Split("grant=")[1].Split(' ')[0];
        rig.Dialogs.ApproveConsent = false;
        rig.Handler.Requests.Clear();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice", $"grant={key}"]);

        exit.Should().Be(1);
        rig.Dialogs.ConsentWindows.Should().Be(2);
        rig.Handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AGrantKeyIssuedForOneUserDoesNotWorkForAnother()
    {
        using var rig = new Rig();
        rig.Store.ReplaceUsers(
        [
            .. rig.Store.AllUsers().Select(u => new UserEdit(u.Service, u.Name, u.Email, u.AccountGuid, u.InternalUserAccountGuid, new PasswordChange.Keep(u.Name))),
            new UserEdit(CredentialService.Service, "bob", "bob@example.com", null, null, new PasswordChange.Set("bob-pw")),
        ]);
        await rig.ServiceCommand().RunAsync(["user=alice"]);
        var key = rig.Error.ToString().Split("grant=")[1].Split(' ')[0];
        rig.Dialogs.ApproveConsent = false;
        rig.Handler.Requests.Clear();

        var exit = await rig.ServiceCommand().RunAsync(["user=bob", $"grant={key}"]);

        exit.Should().Be(1);
        rig.Handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownUserOpensTheUsersWindowWithAToastAndFailsWhenNotSent()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=nobody"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("get-sfclassic-service-token users");
        rig.Dialogs.UsersRequests.Should().ContainSingle().Which.UserName.Should().Be("nobody");
        rig.Dialogs.Toasts.Should().ContainSingle().Which.Should().Be("test.exe requested a user nobody who does not exist. please add one");
        rig.Dialogs.ConsentWindows.Should().Be(0);
        rig.Dialogs.IdentityPrompts.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task UnknownUserWithNoDesktopOpensNothingAndFails()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=nobody"]);

        exit.Should().Be(1);
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.Dialogs.Toasts.Should().BeEmpty();
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task SaveAndSendContinuesThroughTheApprovalWindow()
    {
        using var rig = new Rig();
        rig.Dialogs.UsersResult = UsersOutcome.SavedAndSend;
        rig.Dialogs.OnSendUsers = store => store.ReplaceUsers(
        [
            .. store.AllUsers().Select(user => new UserEdit(user.Service, user.Name, user.Email, user.AccountGuid, user.InternalUserAccountGuid, new PasswordChange.Keep(user.Name))),
            new UserEdit(CredentialService.Service, "nobody", "nobody@example.com", null, null, new PasswordChange.Set("new-pw")),
        ]);

        var exit = await rig.ServiceCommand().RunAsync(["user=nobody"]);

        exit.Should().Be(0);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Handler.Requests.Should().ContainSingle().Which.Form["password"].Should().Be("new-pw");
    }

    [Fact]
    public async Task SaveAndSendRefusedApprovalStillMakesNoHttpCall()
    {
        using var rig = new Rig();
        rig.Dialogs.UsersResult = UsersOutcome.SavedAndSend;
        rig.Dialogs.ApproveConsent = false;
        rig.Dialogs.OnSendUsers = store => store.ReplaceUsers(
        [
            .. store.AllUsers().Select(user => new UserEdit(user.Service, user.Name, user.Email, user.AccountGuid, user.InternalUserAccountGuid, new PasswordChange.Keep(user.Name))),
            new UserEdit(CredentialService.Service, "nobody", "nobody@example.com", null, null, new PasswordChange.Set("new-pw")),
        ]);

        var exit = await rig.ServiceCommand().RunAsync(["user=nobody"]);

        exit.Should().Be(1);
        rig.Handler.Requests.Should().BeEmpty();
        rig.Protector.UnprotectCalls.Should().Be(0);
    }

    [Fact]
    public async Task UnknownEmailFailsNamingUsersAndOpensNothing()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["email=nobody@example.com"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("users");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task NoDesktopFailsWithInstructionsAndMakesNoCalls()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("no interactive desktop").And.Contain("grant=<key>");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ADeniedRequestMakesNoHttpCallAndDecryptsNothing()
    {
        using var rig = new Rig();
        rig.Dialogs.ApproveConsent = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("was not approved");
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnExpiredGrantKeyOpensTheWindowAgain()
    {
        using var rig = new Rig();
        var key = GrantKeys.New();
        rig.Store.Grant(CredentialService.Service, "alice", GrantKeys.Hash(key), DateTime.UtcNow.AddMinutes(-1));
        rig.Dialogs.ApproveConsent = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=alice", $"grant={key}"]);

        exit.Should().Be(1);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task UnusableSettingsFailBeforeAnyApproval()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand(new SettingsLoad<SfClassicServiceAdapterOptions>.Unusable("settings broken")).RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("settings broken");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnEmptyScopeFailsBeforeAnyApproval()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice", "scope="]);

        exit.Should().Be(1);
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnExplicitScopeOverridesTheDefault()
    {
        using var rig = new Rig();

        await rig.ServiceCommand().RunAsync(["user=alice", "scope=sf.paperwork.api sf.user"]);

        rig.Handler.Requests[0].Form["scope"].Should().Be("sf.paperwork.api sf.user");
    }

    [Fact]
    public async Task AServerRefusalIsReportedAndNoTokenIsPrinted()
    {
        using var rig = new Rig(HttpStatusCode.BadRequest);

        var exit = await rig.ServiceCommand().RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.Output.ToString().Should().BeEmpty();
        rig.Error.ToString().Should().Contain("HTTP 400");
        rig.Error.ToString().Should().NotContain(Rig.ServicePassword);
    }

    [Fact]
    public async Task OutWritesTheTokenToAFileInsteadOfStdout()
    {
        using var rig = new Rig();
        var file = Path.Combine(Path.GetTempPath(), "gavin-token-" + Guid.NewGuid().ToString("N") + ".txt");

        try
        {
            var exit = await rig.ServiceCommand().RunAsync(["user=alice", "--out", file]);

            exit.Should().Be(0);
            (await File.ReadAllTextAsync(file)).Should().Be("tok-123");
            rig.Output.ToString().Should().NotContain("tok-123");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ListShowsNamesAndEmailsOnlyWithNoApprovalOrDecryption()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["list"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Contain("alice: alice@example.com").And.NotContain(Rig.ServicePassword).And.NotContain("alice.rest@example.com");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task UsersOpensTheWindowAfterConfirmation()
    {
        using var rig = new Rig();

        var exit = await rig.ServiceCommand().RunAsync(["users"]);

        exit.Should().Be(0);
        rig.Dialogs.IdentityPrompts.Should().Be(1);
        rig.Dialogs.UsersWindows.Should().Be(1);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task UsersNotConfirmedOpensNoWindow()
    {
        using var rig = new Rig();
        rig.Dialogs.ConfirmIdentity = false;

        var exit = await rig.ServiceCommand().RunAsync(["users"]);

        exit.Should().Be(1);
        rig.Dialogs.UsersWindows.Should().Be(0);
    }

    [Fact]
    public async Task UsersWithNoDesktopFailsWithoutPromptingOrHanging()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.ServiceCommand().RunAsync(["users"]);

        exit.Should().Be(1);
        rig.Dialogs.IdentityPrompts.Should().Be(0);
        rig.Dialogs.UsersWindows.Should().Be(0);
    }
}

public sealed class RestTokenCommandTests
{
    [Fact]
    public async Task ApprovedRequestSendsTheAccountGuidAsClientId()
    {
        using var rig = new Rig();

        var exit = await rig.RestCommand().RunAsync(["user=alice"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Be("tok-123");
        var request = rig.Handler.Requests.Should().ContainSingle().Subject;
        request.Url!.ToString().Should().Be("http://localhost/Rest/Token");
        request.Form["client_id"].Should().Be(Rig.AccountGuid);
        request.Form["password"].Should().Be(Rig.RestPassword);
        request.Form.Should().NotContainKey("internal_client_id");
    }

    [Fact]
    public async Task AnInternalUserAlsoSendsInternalClientId()
    {
        using var rig = new Rig();

        await rig.RestCommand().RunAsync(["user=staff"]);

        rig.Handler.Requests[0].Form["internal_client_id"].Should().Be(Rig.InternalGuid);
    }

    [Fact]
    public async Task EnvSelectsANamedEndpoint()
    {
        using var rig = new Rig();

        await rig.RestCommand().RunAsync(["user=alice", "env=dev"]);

        rig.Handler.Requests[0].Url!.ToString().Should().Be("https://rest-dev.example.com/Token");
    }

    [Fact]
    public async Task AnUnknownEnvFailsBeforeAnyApproval()
    {
        using var rig = new Rig();

        var exit = await rig.RestCommand().RunAsync(["user=alice", "env=nope"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("dev");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task UnknownUserOpensTheUsersWindowForTheRestServiceAndFailsWhenNotSent()
    {
        using var rig = new Rig();

        var exit = await rig.RestCommand().RunAsync(["user=nobody"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("get-sfclassic-rest-token users");
        rig.Dialogs.UsersRequests.Should().ContainSingle().Which.Service.Should().Be(CredentialService.Rest);
        rig.Dialogs.ConsentWindows.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ARestUserWithoutAValidAccountGuidFailsBeforeAnyApproval()
    {
        using var rig = new Rig();
        rig.Store.ReplaceUsers(
        [
            new UserEdit(CredentialService.Rest, "bad", "bad@example.com", "not-a-guid", null, new PasswordChange.Set("pw")),
        ]);
        rig.Protector.Reset();

        var exit = await rig.RestCommand().RunAsync(["user=bad"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("not a GUID");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task NoDesktopFailsWithInstructionsAndMakesNoCalls()
    {
        using var rig = new Rig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.RestCommand().RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("grant=<key>");
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ADeniedRequestMakesNoHttpCallAndDecryptsNothing()
    {
        using var rig = new Rig();
        rig.Dialogs.ApproveConsent = false;

        var exit = await rig.RestCommand().RunAsync(["user=alice"]);

        exit.Should().Be(1);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ListShowsNamesEmailsAndGuidsButNeverPasswords()
    {
        using var rig = new Rig();

        var exit = await rig.RestCommand().RunAsync(["list"]);

        exit.Should().Be(0);
        var text = rig.Output.ToString();
        text.Should().Contain("alice: alice.rest@example.com").And.Contain(Rig.AccountGuid).And.Contain("(internal user)");
        text.Should().Contain("dev: https://rest-dev.example.com/Token").And.NotContain(Rig.RestPassword).And.NotContain("alice@example.com");
        rig.AssertNothingHappened();
    }
}

public sealed class RunHurlForwardingTests
{
    [Fact]
    public void GrantIsForwardedToTheServiceTokenCommand()
    {
        Gavin.Plugins.RunHurl.RunHurlPlugin.TokenCommandArguments("alice", "K9", "t.txt")
            .Should().Equal("get-sfclassic-service-token", "user=alice", "grant=K9", "--out", "t.txt");
    }

    [Fact]
    public void NoGrantMeansNoGrantArgument()
    {
        Gavin.Plugins.RunHurl.RunHurlPlugin.TokenCommandArguments("alice", "", "t.txt")
            .Should().Equal("get-sfclassic-service-token", "user=alice", "--out", "t.txt");
    }
}
