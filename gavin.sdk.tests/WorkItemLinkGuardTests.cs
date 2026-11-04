using FluentAssertions;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Sdk.Tests;

public class WorkItemLinkGuardTests
{
    [Theory]
    [InlineData("wip/AB#118537_v2_amz_fba_inbound_shipment_import", "118537")]
    [InlineData("wip/ab#118537_lowercase", "118537")]
    [InlineData("feature/AB-126750-mfa-rollout", "126750")]
    [InlineData("feature/ab-126750-lowercase", "126750")]
    [InlineData("fix/grab-123-handle", null)]
    [InlineData("106977-picking-printing", "106977")]
    [InlineData("chore/tidy-readme", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OwnNumberComesFromTheBranchName(string? branch, string? expected) =>
        WorkItemLinkGuard.OwnNumberFromBranch(branch).Should().Be(expected);

    [Fact]
    public void TheBranchTokenWinsOverALeadingNumber() =>
        WorkItemLinkGuard.OwnNumberFromBranch("123-wip/AB#118537_thing").Should().Be("118537");

    [Fact]
    public void TheOwnNumberIsAllowed() =>
        WorkItemLinkGuard.ForeignTokens("AB#118537", "118537").Should().BeEmpty();

    [Fact]
    public void TheOwnNumberIsAllowedMoreThanOnce() =>
        WorkItemLinkGuard.ForeignTokens("AB#118537 Add the thing\n\nAB#118537\n\n## Summary", "118537")
            .Should().BeEmpty();

    [Fact]
    public void AForeignNumberIsFound() =>
        WorkItemLinkGuard.ForeignTokens("depends on AB#117831 being live", "118537")
            .Should().Equal("AB#117831");

    [Fact]
    public void TheForeignNumberIsFoundAlongsideTheOwnOne() =>
        WorkItemLinkGuard.ForeignTokens("AB#118537\n\nRequires AB#117831 first.", "118537")
            .Should().Equal("AB#117831");

    [Fact]
    public void EveryDistinctForeignNumberIsReported() =>
        WorkItemLinkGuard.ForeignTokens("AB#117831 and AB#117985 and AB#117831 again", "118537")
            .Should().Equal("AB#117831", "AB#117985");

    [Fact]
    public void EveryTokenIsForeignWhenTheBranchHasNoNumber() =>
        WorkItemLinkGuard.ForeignTokens("AB#118537", null).Should().Equal("AB#118537");

    [Fact]
    public void LowercaseTokensAreCaught() =>
        WorkItemLinkGuard.ForeignTokens("see ab#117831", "118537").Should().Equal("ab#117831");

    [Fact]
    public void ABareNumberIsNotAToken() =>
        WorkItemLinkGuard.ForeignTokens("work item 117831, see the docs", "118537").Should().BeEmpty();

    [Fact]
    public void AWorkItemUrlIsNotAToken() =>
        WorkItemLinkGuard.ForeignTokens("[117831](https://dev.azure.com/storefeeder/x/_workitems/edit/117831)", "118537")
            .Should().BeEmpty();

    [Fact]
    public void APullRequestUrlIsNotAToken() =>
        WorkItemLinkGuard.ForeignTokens("https://github.com/StoreFeeder/sfclassic-service/pull/1535", "118537")
            .Should().BeEmpty();

    [Fact]
    public void ATokenWithNoDigitsIsIgnored() =>
        WorkItemLinkGuard.ForeignTokens("the AB# convention links work items", "118537").Should().BeEmpty();

    [Fact]
    public void ALongerDigitRunIsNotTheOwnNumber() =>
        WorkItemLinkGuard.ForeignTokens("AB#1185370", "118537").Should().Equal("AB#1185370");

    [Fact]
    public void ATokenGluedToAWordIsNotAToken() =>
        WorkItemLinkGuard.ForeignTokens("FAB#117831", "118537").Should().BeEmpty();

    [Fact]
    public void AnEmptyTextHasNoTokens() =>
        WorkItemLinkGuard.ForeignTokens("", "118537").Should().BeEmpty();

    [Fact]
    public void BlockingReturnsMinusOneWhenClean() =>
        WorkItemLinkGuard.BlockIfForeignTokensFound("AB#118537 only", "118537", "wip/AB#118537_x", "PR body")
            .Should().Be(-1);

    [Fact]
    public void BlockingReturnsOneWhenAForeignTokenIsPresent() =>
        WorkItemLinkGuard.BlockIfForeignTokensFound("needs AB#117831", "118537", "wip/AB#118537_x", "PR body")
            .Should().Be(1);
}
