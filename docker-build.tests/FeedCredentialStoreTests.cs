using Gavin.Credentials;

namespace Gavin.Plugins.DockerBuild.Tests;

public sealed class FeedCredentialStoreTests
{
    [Fact]
    public void SavedCredentialRoundTripsAndDescribingItDecryptsNothing()
    {
        using var rig = new Rig();

        rig.Store.FeedCredential(StoreFeederFeed.Url).Should().Be(new StoredFeedCredential(StoreFeederFeed.Url, Rig.FakeUser));
        rig.Protector.UnprotectCalls.Should().Be(0);

        rig.Store.FeedCredentialForBuild(StoreFeederFeed.Url).Should().Be(new FeedCredentialLookup.Found(Rig.FakeUser, Rig.FakeToken));
        rig.Protector.UnprotectCalls.Should().Be(1);
    }

    [Fact]
    public void TheTokenIsNotStoredAsPlainText()
    {
        using var rig = new Rig();

        File.ReadAllBytes(rig.Store.DatabasePath).AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(Rig.FakeToken)).Should().Be(-1);
    }

    [Fact]
    public void ABlankTokenKeepsTheStoredOneAndChangesTheUserName()
    {
        using var rig = new Rig();

        rig.Store.SaveFeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, "other-user", new PasswordChange.Set("")));

        rig.Store.FeedCredentialForBuild(StoreFeederFeed.Url).Should().Be(new FeedCredentialLookup.Found("other-user", Rig.FakeToken));
    }

    [Fact]
    public void KeepingATokenThatWasNeverStoredThrows()
    {
        using var rig = new Rig(withCredential: false);

        var save = () => rig.Store.SaveFeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, "u", new PasswordChange.Set("")));

        save.Should().Throw<InvalidOperationException>().WithMessage($"*{StoreFeederFeed.Url}*");
    }

    [Fact]
    public void RemovingTheCredentialLeavesNothingToRead()
    {
        using var rig = new Rig();

        rig.Store.RemoveFeedCredential(StoreFeederFeed.Url).Should().BeTrue();

        rig.Store.FeedCredential(StoreFeederFeed.Url).Should().BeNull();
        rig.Store.FeedCredentialForBuild(StoreFeederFeed.Url).Should().BeOfType<FeedCredentialLookup.NotStored>();
    }

    [Fact]
    public void TheFoundRecordNeverPrintsTheToken() =>
        new FeedCredentialLookup.Found(Rig.FakeUser, Rig.FakeToken).ToString().Should().NotContain(Rig.FakeToken);

    [Fact]
    public void FeedGrantsAreListedUnderTheirOwnServiceAndTheFeedHasNoUsers()
    {
        using var rig = new Rig();
        rig.Store.Grant(CredentialService.NuGetFeed, StoreFeederFeed.Url, GrantKeys.Hash(GrantKeys.New()), DateTime.UtcNow.AddHours(1));

        rig.Store.ActiveGrants(DateTime.UtcNow).Should().ContainSingle().Which.Service.Should().Be(CredentialService.NuGetFeed);
        rig.Store.Users(CredentialService.NuGetFeed).Should().BeEmpty();
    }

    [Fact]
    public void EveryServiceKeyMapsBack()
    {
        foreach (var service in Enum.GetValues<CredentialService>())
            CredentialServices.FromKey(service.Key()).Should().Be(service);

        CredentialServices.FromKey("unknown").Should().BeNull();
    }

    [Fact]
    public void ValidationCollectsAMissingUserNameAndAMissingToken()
    {
        var problems = CredentialValidation.FeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, " ", new PasswordChange.Set("")), tokenAlreadyStored: false);

        problems.Select(problem => problem.Field).Should().Equal("userName", "token");
    }

    [Fact]
    public void ValidationAcceptsABlankTokenWhenOneIsStored() =>
        CredentialValidation.FeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, "gavin-sf", new PasswordChange.Set("")), tokenAlreadyStored: true)
            .Should().BeEmpty();

    [Fact]
    public void ValidationRefusesATokenWithWhitespaceWithoutEchoingIt()
    {
        var problem = CredentialValidation.FeedCredential(new FeedCredentialEdit(StoreFeederFeed.Url, "u", new PasswordChange.Set("ghp_abc def")), tokenAlreadyStored: true)
            .Should().ContainSingle().Subject;

        problem.Field.Should().Be("token");
        problem.Message.Should().NotContain("ghp_abc");
    }

    [Theory]
    [InlineData("gavin-sf", true)]
    [InlineData("a", true)]
    [InlineData("-lead", false)]
    [InlineData("trail-", false)]
    [InlineData("dou--ble", false)]
    [InlineData("under_score", false)]
    [InlineData("a234567890123456789012345678901234567890", false)]
    public void GitHubUserNames(string name, bool valid) =>
        CredentialValidation.IsValidGitHubUserName(name).Should().Be(valid);
}
