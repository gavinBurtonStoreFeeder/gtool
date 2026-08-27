using FluentAssertions;
using Gavin.Plugins.ListPrs;
using Xunit;

namespace ListPrs.Tests;

public class ShouldSkipAuthorTests
{
    [Fact]
    public void Null_Author_IsSkipped()
    {
        ListPrsPlugin.ShouldSkipAuthor(null).Should().BeTrue();
    }

    [Fact]
    public void Human_Author_IsNotSkipped()
    {
        var author = new GhAuthor("kkolodzi", false);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeFalse();
    }

    [Fact]
    public void Copilot_Bot_IsSkipped()
    {
        var author = new GhAuthor("copilot-pull-request-reviewer[bot]", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeTrue();
    }

    [Fact]
    public void Codex_Bot_IsSkipped()
    {
        var author = new GhAuthor("chatgpt-codex-connector[bot]", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeTrue();
    }

    [Fact]
    public void Dependabot_IsNotSkipped()
    {
        var author = new GhAuthor("app/dependabot", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeFalse();
    }

    [Fact]
    public void Dependabot_BotSuffix_IsNotSkipped()
    {
        var author = new GhAuthor("dependabot[bot]", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeFalse();
    }

    [Fact]
    public void Generic_Bot_IsSkipped()
    {
        var author = new GhAuthor("some-ci-bot", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeTrue();
    }

    [Fact]
    public void IsBot_True_Flag_Only_IsSkipped()
    {
        var author = new GhAuthor("mystery-account", true);
        ListPrsPlugin.ShouldSkipAuthor(author).Should().BeTrue();
    }
}
