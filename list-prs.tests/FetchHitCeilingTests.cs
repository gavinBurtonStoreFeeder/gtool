using FluentAssertions;
using Gavin.Plugins.ListPrs;
using Xunit;

namespace ListPrs.Tests;

public class FetchHitCeilingTests
{
    [Fact]
    public void Fewer_Than_Limit_Is_Complete()
    {
        ListPrsPlugin.FetchHitCeiling(122, 1000).Should().BeFalse();
    }

    [Fact]
    public void One_Below_The_Limit_Is_Complete()
    {
        ListPrsPlugin.FetchHitCeiling(999, 1000).Should().BeFalse();
    }

    [Fact]
    public void Exactly_The_Limit_Is_Truncated()
    {
        ListPrsPlugin.FetchHitCeiling(1000, 1000).Should().BeTrue();
    }

    [Fact]
    public void More_Than_The_Limit_Is_Truncated()
    {
        ListPrsPlugin.FetchHitCeiling(1001, 1000).Should().BeTrue();
    }

    [Fact]
    public void Fetched_Count_Decides_Not_The_Smaller_Emitted_Row_Count()
    {
        const int limit = 100;
        const int fetched = 100;
        const int emittedAfterDraftAndBotFilters = 87;

        ListPrsPlugin.FetchHitCeiling(fetched, limit).Should().BeTrue();
        ListPrsPlugin.FetchHitCeiling(emittedAfterDraftAndBotFilters, limit).Should().BeFalse();
    }
}
