using FluentAssertions;
using Gavin.Lib;
using Xunit;

namespace Gavin.Lib.Tests;

public class WorkItemTagsTests
{
    private static TagChange Adding(params string[] tags) => new(tags, []);

    private static TagChange Removing(params string[] tags) => new([], tags);

    [Fact]
    public void TagsSplitOnSemicolonsAndNewlinesAndAreTrimmed() =>
        WorkItemTags.Parse("Alpha; Beta\r\n Gamma \n\n;Delta;").Should().Equal("Alpha", "Beta", "Gamma", "Delta");

    [Fact]
    public void ARepeatedTagIsParsedOnceWhateverItsCasing() =>
        WorkItemTags.Parse("Psykers;psykers;PSYKERS").Should().Equal("Psykers");

    [Fact]
    public void NoTagsParseToAnEmptyList() =>
        WorkItemTags.Parse(null).Should().BeEmpty();

    [Fact]
    public void AnAddedTagIsAppendedAndEveryExistingTagIsKept()
    {
        var merge = WorkItemTags.Merge("Alpha; Beta", Adding("Gamma"));

        merge.Changed.Should().BeTrue();
        merge.Tags.Should().Equal("Alpha", "Beta", "Gamma");
        merge.Added.Should().Equal("Gamma");
        merge.StoredValue.Should().Be("Alpha; Beta; Gamma");
    }

    [Fact]
    public void ATagAlreadyPresentIsNotAddedAgain()
    {
        var merge = WorkItemTags.Merge("Alpha; Beta", Adding("Beta"));

        merge.Changed.Should().BeFalse();
        merge.Tags.Should().Equal("Alpha", "Beta");
    }

    [Fact]
    public void ATagPresentInAnotherCasingIsNotAddedAgainAndKeepsItsOwnCasing()
    {
        var merge = WorkItemTags.Merge("Alpha; Beta", Adding("BETA", "alpha"));

        merge.Changed.Should().BeFalse();
        merge.StoredValue.Should().Be("Alpha; Beta");
    }

    [Fact]
    public void OnlyTheNewTagsOfAMixedAddAreReportedAsAdded() =>
        WorkItemTags.Merge("Alpha", Adding("alpha", "Beta")).Added.Should().Equal("Beta");

    [Fact]
    public void ARemovedTagIsMatchedCaseInsensitivelyAndTheRestAreKept()
    {
        var merge = WorkItemTags.Merge("Alpha; Beta; Gamma", Removing("BETA"));

        merge.Changed.Should().BeTrue();
        merge.Removed.Should().Equal("Beta");
        merge.StoredValue.Should().Be("Alpha; Gamma");
    }

    [Fact]
    public void RemovingATagThatIsNotThereChangesNothing() =>
        WorkItemTags.Merge("Alpha", Removing("Beta")).Changed.Should().BeFalse();

    [Fact]
    public void RemovingTheLastTagStoresAnEmptyValue() =>
        WorkItemTags.Merge("Alpha", Removing("alpha")).StoredValue.Should().BeEmpty();

    [Fact]
    public void TagsAreAddedToAWorkItemThatHasNone() =>
        WorkItemTags.Merge("", Adding("Alpha", "Beta")).StoredValue.Should().Be("Alpha; Beta");

    [Fact]
    public void ADifferentlySpacedButIdenticalTagListIsNotAChange() =>
        WorkItemTags.Merge("Alpha;Beta", Adding("Beta")).Changed.Should().BeFalse();

    [Fact]
    public void NoTagFilesIsAnEmptyChange()
    {
        var read = WorkItemTags.ParseChange(null, null);

        read.Ok.Should().BeTrue();
        read.Change.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void ATagFileNamingNoTagsIsRefused()
    {
        var read = WorkItemTags.ParseChange(" ;\n", null);

        read.Ok.Should().BeFalse();
        read.Problem.Should().Contain(WorkItemTags.AddFileName);
    }

    [Fact]
    public void ATagInBothFilesIsRefusedWhateverItsCasing()
    {
        var read = WorkItemTags.ParseChange("Alpha\nBeta", "beta");

        read.Ok.Should().BeFalse();
        read.Problem.Should().Contain("Beta");
    }

    [Fact]
    public async Task TagFilesAreReadFromTheContentDirectory()
    {
        var dir = Directory.CreateTempSubdirectory("gavin-tags-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, WorkItemTags.AddFileName), "Alpha\nBeta; Gamma\n");
            await File.WriteAllTextAsync(Path.Combine(dir, WorkItemTags.RemoveFileName), "Delta");

            var read = await WorkItemTags.ReadChangeAsync(dir);

            read.Ok.Should().BeTrue();
            read.Change.Add.Should().Equal("Alpha", "Beta", "Gamma");
            read.Change.Remove.Should().Equal("Delta");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("tags.txt")]
    [InlineData("tags.md")]
    [InlineData("tags-add.md")]
    [InlineData("tags-remove.md")]
    [InlineData("tags.html")]
    [InlineData("tags-add.html")]
    [InlineData("tags-remove.html")]
    public async Task AMisnamedTagFileIsRefusedEvenBesideTheRealOne(string misnamed)
    {
        var dir = Directory.CreateTempSubdirectory("gavin-tags-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, WorkItemTags.AddFileName), "Alpha");
            await File.WriteAllTextAsync(Path.Combine(dir, misnamed), "Beta");

            var read = await WorkItemTags.ReadChangeAsync(dir);

            read.Ok.Should().BeFalse();
            read.Problem.Should().StartWith(misnamed).And.Contain(WorkItemTags.AddFileName).And.Contain(WorkItemTags.RemoveFileName);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("tags.html")]
    [InlineData("tags-add.html")]
    [InlineData("tags-remove.html")]
    public async Task AMisnamedTagFileIsRefusedWhenItIsTheOnlyFile(string misnamed)
    {
        var dir = Directory.CreateTempSubdirectory("gavin-tags-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, misnamed), "<p>Beta</p>");

            var read = await WorkItemTags.ReadChangeAsync(dir);

            read.Ok.Should().BeFalse();
            read.Problem.Should().StartWith(misnamed);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void FilesHoldingNamesOnlyTheFileWhoseTagsMatch()
    {
        var change = new TagChange(["Alpha"], ["Be-ta"]);

        WorkItemTags.FilesHolding(change, tag => tag.Contains('-')).Should().Equal(WorkItemTags.RemoveFileName);
        WorkItemTags.FilesHolding(change, tag => tag.Length > 0).Should().Equal(WorkItemTags.AddFileName, WorkItemTags.RemoveFileName);
        WorkItemTags.FilesHolding(change, _ => false).Should().BeEmpty();
    }

    [Fact]
    public void TheReportSaysWhatChangedAndWhatWasAlreadyInPlace()
    {
        var change = new TagChange(["Alpha", "Gamma"], ["Beta", "Zeta"]);

        WorkItemTags.Report(change, WorkItemTags.Merge("alpha; Beta", change)).Should().Equal(
            "tag added: Gamma",
            "tag removed: Beta",
            "tag already there: Alpha",
            "tag not there to remove: Zeta");
    }
}
