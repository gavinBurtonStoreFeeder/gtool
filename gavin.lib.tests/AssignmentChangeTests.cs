using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

public class AssignmentChangeTests
{
    [Theory]
    [InlineData("--unassign")]
    [InlineData("--UNASSIGN")]
    [InlineData("  --unassign  ")]
    public void RecognisesTheFlagWhateverTheCasingOrPadding(string arg) =>
        AssignmentChange.IsUnassignFlag(arg).Should().BeTrue();

    [Theory]
    [InlineData("--unassigned")]
    [InlineData("unassign")]
    [InlineData("-unassign")]
    [InlineData("update")]
    [InlineData("124643")]
    public void DoesNotMistakeSomethingElseForTheFlag(string arg) =>
        AssignmentChange.IsUnassignFlag(arg).Should().BeFalse();

    [Fact]
    public void TheFlagAloneClears() =>
        AssignmentChange.Decide(unassignRequested: true, assignedToFile: null)
            .Kind.Should().Be(AssignmentChangeKind.Clear);

    [Fact]
    public void AFileAloneAssigns() =>
        AssignmentChange.Decide(unassignRequested: false, assignedToFile: @"C:\tmp\ado-1\assigned-to.txt")
            .Kind.Should().Be(AssignmentChangeKind.FromFile);

    [Fact]
    public void NeitherLeavesTheAssigneeAlone() =>
        AssignmentChange.Decide(unassignRequested: false, assignedToFile: null)
            .Kind.Should().Be(AssignmentChangeKind.LeaveAsIs);

    [Fact]
    public void BothIsRefusedRatherThanOneWinning()
    {
        var change = AssignmentChange.Decide(unassignRequested: true, assignedToFile: @"C:\tmp\ado-1\assigned-to.txt");

        change.Kind.Should().Be(AssignmentChangeKind.Contradictory);
        change.Refusal.Should().Contain("--unassign");
        change.Refusal.Should().Contain("assigned-to.txt");
    }
}
