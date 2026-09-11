using FluentAssertions;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Sdk.Tests;

public class EmDashGuardTests
{
    [Theory]
    [InlineData("a body with an em dash — here")]
    [InlineData("—")]
    [InlineData("## Heading — subtitle")]
    [InlineData("trailing —")]
    [InlineData("— leading")]
    [InlineData("<p>inside markup —</p>")]
    public void FindsAnEmDashWhereverItSits(string text) =>
        EmDashGuard.Contains(text).Should().BeTrue();

    [Theory]
    [InlineData("a plain hyphen - here")]
    [InlineData("an en dash – is a different character")]
    [InlineData("a range 1-2")]
    [InlineData("a double hyphen -- as used in the refusal messages")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("&mdash;")]
    public void PassesEverythingThatIsNotAnEmDash(string text) =>
        EmDashGuard.Contains(text).Should().BeFalse();

    [Fact]
    public void TheConstantIsTheRealCharacterNotAnEntity()
    {
        EmDashGuard.EmDash.Should().Be("—");
        EmDashGuard.EmDash.Should().HaveLength(1);
    }

    [Theory]
    [InlineData("a body with an em dash — here")]
    [InlineData("—")]
    public void BlockIfFoundRefusesWithOne(string text) =>
        EmDashGuard.BlockIfFound(text, "a title").Should().Be(1);

    [Theory]
    [InlineData("a plain hyphen - here")]
    [InlineData("an en dash – here")]
    [InlineData("")]
    public void BlockIfFoundReturnsMinusOneToProceed(string text) =>
        EmDashGuard.BlockIfFound(text, "a title").Should().Be(-1);
}
