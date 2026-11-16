using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

public class WorkItemFieldReportTests
{
    private static readonly FieldValue AreaPath = new(AdoFields.Bug.AreaPath, "StoreFeeder Classic");
    private static readonly FieldValue Resolution = new(AdoFields.Bug.Resolution, "<p>done</p>");

    private static readonly Dictionary<string, string> Sources = new()
    {
        [AdoFields.Bug.AreaPath.Key] = "area-path.txt",
        [AdoFields.Bug.Resolution.Key] = "resolution.md",
    };

    [Fact]
    public void AFieldAlreadyHoldingItsValueIsReportedOnceAsSameAndNeverAsSend()
    {
        var result = WorkItemWriteResult.NothingToChange with { Unchanged = [AdoFields.Bug.AreaPath.Key] };

        var lines = WorkItemFieldReport.Lines([AreaPath], Sources, result);

        lines.Should().ContainSingle().Which.Should().StartWith("same  area-path");
    }

    [Fact]
    public void AFieldThatWasWrittenIsReportedAsSendAndNotAsSame()
    {
        var result = new WorkItemWriteResult(true, string.Empty, [AdoFields.Bug.Resolution.Key], [], TagMerge.Unchanged);

        var lines = WorkItemFieldReport.Lines([Resolution], Sources, result);

        lines.Should().ContainSingle().Which.Should().Be(
            $"send  {AdoFields.Bug.Resolution.Key} -> {AdoFields.Bug.Resolution.RefName}   (from resolution.md)");
    }

    [Fact]
    public void ASentFieldAndAnUnchangedFieldEachGetTheirOwnSingleLine()
    {
        var result = new WorkItemWriteResult(true, string.Empty, [AdoFields.Bug.Resolution.Key], [], TagMerge.Unchanged)
        {
            Unchanged = [AdoFields.Bug.AreaPath.Key],
        };

        var lines = WorkItemFieldReport.Lines([AreaPath, Resolution], Sources, result);

        lines.Should().HaveCount(2);
        lines.Count(line => line.StartsWith("send  area-path")).Should().Be(0);
        lines.Count(line => line.StartsWith("same  area-path")).Should().Be(1);
        lines.Count(line => line.StartsWith($"send  {AdoFields.Bug.Resolution.Key}")).Should().Be(1);
    }
}
