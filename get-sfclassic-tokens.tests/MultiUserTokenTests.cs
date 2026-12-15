using Gavin.Credentials;

namespace Gavin.Plugins.SfClassicTokens.Tests;

public sealed class MultiUserServiceTokenTests
{
    private static Rig TwoUserRig()
    {
        var rig = new Rig();
        rig.AddUser(CredentialService.Service, "bob", "bob@example.com");
        rig.Handler.TokenPerUsername();
        return rig;
    }

    [Fact]
    public async Task TwoUsersAreApprovedByOneWindowWithOneDecryptionEachAndAGrantStoredPerUser()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob"]);

        exit.Should().Be(0);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Dialogs.ConsentRequests.Should().ContainSingle().Which.UserNames.Should().Equal("alice", "bob");
        rig.Protector.UnprotectCalls.Should().Be(2);
        rig.Handler.Requests.Select(r => r.Form["username"]).Should().Equal("alice@example.com", "bob@example.com");

        var key = rig.PrintedGrantKey();
        rig.Store.ActiveGrant(CredentialService.Service, "alice", key, DateTime.UtcNow).Should().NotBeNull();
        rig.Store.ActiveGrant(CredentialService.Service, "bob", key, DateTime.UtcNow).Should().NotBeNull();
    }

    [Fact]
    public async Task TheResponseIsATsvWithAHeaderAndOneRowPerUserInRequestOrderNamedAsGiven()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=BOB,alice"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Be("user\ttoken\nBOB\ttok-bob\nalice\ttok-alice\n");
    }

    [Fact]
    public async Task EmailsAreTheRowNamesWhenEmailIsTheList()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["email=bob@example.com,alice@example.com"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Be("user\ttoken\nbob@example.com\ttok-bob\nalice@example.com\ttok-alice\n");
    }

    [Fact]
    public async Task OutWritesTheTsvToTheFileAndNoTokenToStdout()
    {
        using var rig = TwoUserRig();
        var file = Path.Combine(Path.GetTempPath(), "gavin-tokens-" + Guid.NewGuid().ToString("N") + ".tsv");

        try
        {
            var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", "--out", file]);

            exit.Should().Be(0);
            (await File.ReadAllTextAsync(file)).Should().Be("user\ttoken\nalice\ttok-alice\nbob\ttok-bob\n");
            rig.Output.ToString().Should().NotContain("tok-");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task OneEnvAndScopeApplyToEveryUser()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", "env=local", "scope=sf.user"]);

        exit.Should().Be(0);
        rig.Handler.Requests.Should().HaveCount(2).And.OnlyContain(r =>
            r.Url!.ToString() == "http://localhost:5000/connect/token" && r.Form["scope"] == "sf.user");
    }

    [Fact]
    public async Task ASingleUserStillPrintsABareToken()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=bob"]);

        exit.Should().Be(0);
        rig.Output.ToString().Should().Be("tok-bob");
        rig.Dialogs.ConsentRequests.Should().ContainSingle().Which.UserNames.Should().Equal("bob");
    }

    [Fact]
    public async Task AnUnknownUserInAListIsRefusedWithNoWindowHttpCallOrDecryption()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,nobody"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("nobody").And.Contain("get-sfclassic-service-token users");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.Dialogs.Toasts.Should().BeEmpty();
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnUnknownEmailInAListIsRefusedWithNoWindowHttpCallOrDecryption()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["email=alice@example.com,nobody@example.com"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("nobody@example.com");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Theory]
    [InlineData("user=alice,alice")]
    [InlineData("user=alice,ALICE")]
    [InlineData("email=alice@example.com,Alice@Example.com")]
    public async Task ADuplicatedNameIsRefusedWithNoWindowHttpCallOrDecryption(string argument)
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync([argument]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("more than once");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Theory]
    [InlineData("user=alice,")]
    [InlineData("user=,alice")]
    [InlineData("user=alice,,bob")]
    [InlineData("user=alice, ")]
    public async Task AnEmptyNameInAListIsRefusedWithNoWindowHttpCallOrDecryption(string argument)
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync([argument]);

        exit.Should().Be(1);
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnUnknownEnvWithAListIsRefusedWithNoWindowHttpCallOrDecryption()
    {
        using var rig = TwoUserRig();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", "env=nope"]);

        exit.Should().Be(1);
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AFailureOnTheSecondUserWritesNoFileNamesTheUserAndPrintsNoToken()
    {
        using var rig = TwoUserRig();
        rig.Handler.TokenPerUsername(failFor: "bob@example.com");
        var file = Path.Combine(Path.GetTempPath(), "gavin-tokens-" + Guid.NewGuid().ToString("N") + ".tsv");

        try
        {
            var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", "--out", file]);

            exit.Should().Be(1);
            File.Exists(file).Should().BeFalse();
            rig.Error.ToString().Should().Contain("'bob'").And.Contain("HTTP 400").And.NotContain("tok-alice");
            rig.Output.ToString().Should().NotContain("tok-");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task AFailureOnTheSecondUserPrintsNoTokenOnStdout()
    {
        using var rig = TwoUserRig();
        rig.Handler.TokenPerUsername(failFor: "bob@example.com");

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob"]);

        exit.Should().Be(1);
        rig.Output.ToString().Should().BeEmpty();
        rig.Error.ToString().Should().Contain("'bob'");
    }

    [Fact]
    public async Task TheGrantKeyIsReusedForTheSameSetWithoutAWindow()
    {
        using var rig = TwoUserRig();
        await rig.ServiceCommand().RunAsync(["user=alice,bob"]);
        var key = rig.PrintedGrantKey();
        rig.Output.GetStringBuilder().Clear();
        rig.Error.GetStringBuilder().Clear();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", $"grant={key}"]);

        exit.Should().Be(0);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Handler.Requests.Should().HaveCount(4);
        rig.Output.ToString().Should().Be("user\ttoken\nalice\ttok-alice\nbob\ttok-bob\n");
    }

    [Fact]
    public async Task AGrantKeyForOneUserDoesNotCoverALargerSet()
    {
        using var rig = TwoUserRig();
        await rig.ServiceCommand().RunAsync(["user=alice"]);
        var key = rig.PrintedGrantKey();
        rig.Dialogs.ApproveConsent = false;
        rig.Handler.Requests.Clear();
        rig.Protector.Reset();

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob", $"grant={key}"]);

        exit.Should().Be(1);
        rig.Dialogs.ConsentWindows.Should().Be(2);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task ADeniedListMakesNoHttpCallAndDecryptsNothing()
    {
        using var rig = TwoUserRig();
        rig.Dialogs.ApproveConsent = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("was not approved");
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task NoDesktopNamesTheWholeListInTheInstructions()
    {
        using var rig = TwoUserRig();
        rig.Dialogs.CanShowWindows = false;

        var exit = await rig.ServiceCommand().RunAsync(["user=alice,bob"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("user=alice,bob").And.Contain("grant=<key>");
        rig.AssertNothingHappened();
    }
}

public sealed class MultiUserRestTokenTests
{
    [Fact]
    public async Task TwoRestUsersGetOneWindowAndATsvWithEachUsersOwnClientIds()
    {
        using var rig = new Rig();
        rig.Handler.TokenPerUsername();

        var exit = await rig.RestCommand().RunAsync(["user=staff,alice", "env=dev"]);

        exit.Should().Be(0);
        rig.Dialogs.ConsentWindows.Should().Be(1);
        rig.Protector.UnprotectCalls.Should().Be(2);
        rig.Output.ToString().Should().Be("user\ttoken\nstaff\ttok-staff\nalice\ttok-alice.rest\n");
        rig.Handler.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Url!.ToString() == "https://rest-dev.example.com/Token");
        rig.Handler.Requests[0].Form["internal_client_id"].Should().Be(Rig.InternalGuid);
        rig.Handler.Requests[1].Form.Should().NotContainKey("internal_client_id");
    }

    [Fact]
    public async Task ARestUserWithABadAccountGuidInAListRefusesTheWholeRequestBeforeAnyApproval()
    {
        using var rig = new Rig();
        rig.AddUser(CredentialService.Rest, "bad", "bad@example.com", "not-a-guid");

        var exit = await rig.RestCommand().RunAsync(["user=alice,bad"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("not a GUID");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }

    [Fact]
    public async Task AnUnknownRestUserInAListOpensNoUsersWindow()
    {
        using var rig = new Rig();

        var exit = await rig.RestCommand().RunAsync(["user=alice,nobody"]);

        exit.Should().Be(1);
        rig.Error.ToString().Should().Contain("get-sfclassic-rest-token users");
        rig.Dialogs.WindowsOpened.Should().Be(0);
        rig.AssertNothingHappened();
    }
}
