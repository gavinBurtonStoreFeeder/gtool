using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

public class AdoFieldsTests
{
    private static AdoField Discovery => AdoFields.Bug.DiscoveryAndLiveStatus;

    [Fact]
    public void DiscoveryAndLiveStatusUsesTheKeyTheFieldFileIsNamedAfter() =>
        Discovery.Key.Should().Be("discovery-and-live-status");

    [Fact]
    public void DiscoveryAndLiveStatusPatchesTheCustomField() =>
        Discovery.RefName.Should().Be("Custom.DiscoveryandLiveStatus");

    [Fact]
    public void DiscoveryAndLiveStatusIsSentAsPlainText() =>
        Discovery.ExpectedFormat.Should().Be(ExpectedFormat.PlainText);

    [Fact]
    public void DiscoveryAndLiveStatusOffersTheFourValuesAdoAllows() =>
        Discovery.AllowedValues.Should().Equal(
            "LIVE",
            "Test Env - Also on LIVE",
            "Test Env - LIVE Check Required",
            "Test Env - Not on LIVE");

    [Fact]
    public void DiscoveryAndLiveStatusIsInTheBugFieldList() =>
        AdoFields.Bug.All.Should().Contain(Discovery);

    [Fact]
    public void DiscoveryAndLiveStatusResolvesByKeyOnBugs() =>
        AdoFields.Resolve("discovery-and-live-status", AdoFields.Bug.All).Should().Be(Discovery);

    [Fact]
    public void DiscoveryAndLiveStatusResolvesByReferenceNameOnBugs() =>
        AdoFields.Resolve("Custom.DiscoveryandLiveStatus", AdoFields.Bug.All).Should().Be(Discovery);

    [Fact]
    public void DiscoveryAndLiveStatusIsNotAPbiField() =>
        AdoFields.Resolve("discovery-and-live-status", AdoFields.Pbi.All).Should().BeNull();

    [Fact]
    public void DiscoveryAndLiveStatusIsNotAFeatureField() =>
        AdoFields.Resolve("discovery-and-live-status", AdoFields.Feature.All).Should().BeNull();

    [Theory]
    [InlineData("LIVE", "LIVE")]
    [InlineData("live", "LIVE")]
    [InlineData("  LIVE  ", "LIVE")]
    [InlineData("test env - also on live", "Test Env - Also on LIVE")]
    [InlineData("TEST ENV - LIVE CHECK REQUIRED", "Test Env - LIVE Check Required")]
    [InlineData("Test Env - Not on LIVE", "Test Env - Not on LIVE")]
    public void AnyCasingOfAnAllowedValueNormalisesToAdosSpelling(string raw, string expected)
    {
        AdoFields.TryNormaliseValue(Discovery, raw, out var normalised).Should().BeTrue();
        normalised.Should().Be(expected);
    }

    [Theory]
    [InlineData("Test Env")]
    [InlineData("Not on LIVE")]
    [InlineData("LIVE Check Required")]
    [InlineData("yes")]
    [InlineData("Test Env- Not on LIVE")]
    public void AValueAdoWouldRejectIsRefusedHere(string raw) =>
        AdoFields.TryNormaliseValue(Discovery, raw, out _).Should().BeFalse();

    [Fact]
    public void TheValueListNamesEveryAllowedValue() =>
        AdoFields.ValueList(Discovery).Should().Be(
            "LIVE, Test Env - Also on LIVE, Test Env - LIVE Check Required, Test Env - Not on LIVE");
}
