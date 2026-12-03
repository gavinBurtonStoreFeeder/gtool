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

    [Fact]
    public void RequiresLiveTestingIsOnPbisAndBugsUnderTheSameKeyAndReferenceName()
    {
        AdoFields.Resolve("requires-live-testing", AdoFields.Pbi.All)!.RefName.Should().Be("Custom.Requireslivetesting");
        AdoFields.Resolve("requires-live-testing", AdoFields.Bug.All)!.RefName.Should().Be("Custom.Requireslivetesting");
    }

    [Fact]
    public void LiveTestingNoteIsOnPbisAndBugsUnderTheSameKeyAndReferenceName()
    {
        AdoFields.Resolve("live-testing-note", AdoFields.Pbi.All)!.RefName.Should().Be("Custom.LiveTestingNote");
        AdoFields.Resolve("live-testing-note", AdoFields.Bug.All)!.RefName.Should().Be("Custom.LiveTestingNote");
    }

    [Theory]
    [InlineData("requires-live-testing")]
    [InlineData("live-testing-note")]
    public void TheLiveTestingFieldsAreNotFeatureFields(string key) =>
        AdoFields.Resolve(key, AdoFields.Feature.All).Should().BeNull();

    [Theory]
    [InlineData("true", "true")]
    [InlineData("TRUE", "true")]
    [InlineData(" False ", "false")]
    public void RequiresLiveTestingTakesTrueOrFalseInAnyCasing(string raw, string expected)
    {
        AdoFields.TryNormaliseValue(AdoFields.Pbi.RequiresLiveTesting, raw, out var normalised).Should().BeTrue();
        normalised.Should().Be(expected);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public void RequiresLiveTestingRefusesAnythingElse(string raw) =>
        AdoFields.TryNormaliseValue(AdoFields.Pbi.RequiresLiveTesting, raw, out _).Should().BeFalse();

    [Theory]
    [InlineData("""{"Custom.Requireslivetesting":true}""", "true", true)]
    [InlineData("""{"Custom.Requireslivetesting":true}""", "false", false)]
    [InlineData("""{"Custom.Requireslivetesting":false}""", "false", true)]
    [InlineData("""{"Custom.Requireslivetesting":false}""", "true", false)]
    [InlineData("""{}""", "true", false)]
    public void ABooleanFieldAlreadyHoldingTheValueIsNotResent(string fieldsJson, string value, bool expected)
    {
        var fields = System.Text.Json.Nodes.JsonNode.Parse(fieldsJson)!.AsObject();

        WorkItemFieldWriter.AlreadyHolds(fields, new FieldValue(AdoFields.Pbi.RequiresLiveTesting, value))
            .Should().Be(expected);
    }
}
