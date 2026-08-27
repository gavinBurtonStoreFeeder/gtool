using FluentAssertions;
using Gavin.Plugins.GetPrComments;
using Xunit;

namespace GetPrComments.Tests;

public class ParseReviewCommentsTests
{
    [Fact]
    public void ParsesAuthorPathAndBody()
    {
        var json = """
        [
          {
            "user": {"login": "NeilRobinsonSF"},
            "body": "The expression lands at DECIMAL(38,6)",
            "path": "src/Queries/SalesOverTimeQuery.cs",
            "created_at": "2026-08-17T09:35:18Z"
          }
        ]
        """;

        var rows = GetPrCommentsPlugin.ParseReviewComments(json);

        rows.Should().HaveCount(1);
        rows[0].Author.Should().Be("NeilRobinsonSF");
        rows[0].File.Should().Be("src/Queries/SalesOverTimeQuery.cs");
        rows[0].Type.Should().Be("review");
        rows[0].Date.Should().Be("2026-08-17");
        rows[0].BodyPreview.Should().Be("The expression lands at DECIMAL(38,6)");
    }

    [Fact]
    public void ReplyHasReplyType()
    {
        var json = """
        [
          {
            "user": {"login": "sfJamesMoran"},
            "body": "Fixed in latest commit",
            "path": "src/Rules/CurrencyRuleBuilder.cs",
            "created_at": "2026-08-04T13:22:36Z",
            "in_reply_to_id": 3665493368
          }
        ]
        """;

        var rows = GetPrCommentsPlugin.ParseReviewComments(json);

        rows.Should().HaveCount(1);
        rows[0].Type.Should().Be("reply");
    }

    [Fact]
    public void IncludesBotComments()
    {
        var json = """
        [
          {
            "user": {"login": "copilot-pull-request-reviewer"},
            "body": "This narrows an existing contract",
            "path": "src/Contracts/SalesByChannelSummary.cs",
            "created_at": "2026-08-17T08:33:24Z"
          },
          {
            "user": {"login": "NeilRobinsonSF"},
            "body": "Checked with Damian",
            "path": "src/Contracts/SalesByChannelSummary.cs",
            "created_at": "2026-08-17T08:40:28Z",
            "in_reply_to_id": 3794877837
          }
        ]
        """;

        var rows = GetPrCommentsPlugin.ParseReviewComments(json);

        rows.Should().HaveCount(2);
        rows[0].Author.Should().Be("copilot-pull-request-reviewer");
        rows[1].Author.Should().Be("NeilRobinsonSF");
    }

    [Fact]
    public void EmptyArrayReturnsNoRows()
    {
        var rows = GetPrCommentsPlugin.ParseReviewComments("[]");
        rows.Should().BeEmpty();
    }
}

public class ParseIssueCommentsTests
{
    [Fact]
    public void ParsesAuthorAndBody()
    {
        var json = """
        [
          {
            "user": {"login": "NeilRobinsonSF"},
            "body": "Checked via Claude against a real SQL Server 2022",
            "created_at": "2026-08-18T10:56:24Z"
          }
        ]
        """;

        var rows = GetPrCommentsPlugin.ParseIssueComments(json);

        rows.Should().HaveCount(1);
        rows[0].Author.Should().Be("NeilRobinsonSF");
        rows[0].Type.Should().Be("issue");
        rows[0].File.Should().Be("-");
        rows[0].Date.Should().Be("2026-08-18");
    }

    [Fact]
    public void IncludesBotComments()
    {
        var json = """
        [
          {
            "user": {"login": "sonarqubecloud[bot]"},
            "body": "Quality Gate passed",
            "created_at": "2026-08-04T12:28:06Z"
          }
        ]
        """;

        var rows = GetPrCommentsPlugin.ParseIssueComments(json);
        rows.Should().HaveCount(1);
        rows[0].Author.Should().Be("sonarqubecloud[bot]");
    }
}

public class OneLineTests
{
    [Fact]
    public void CollapsesNewlinesAndWhitespace()
    {
        var input = "Line one\r\nLine two\n\nLine three";
        GetPrCommentsPlugin.OneLine(input, 200).Should().Be("Line one Line two Line three");
    }

    [Fact]
    public void TruncatesAtMaxLength()
    {
        var input = new string('X', 300);
        GetPrCommentsPlugin.OneLine(input, 200).Should().HaveLength(200);
    }

    [Fact]
    public void TrimsLeadingAndTrailingWhitespace()
    {
        GetPrCommentsPlugin.OneLine("  hello  ", 200).Should().Be("hello");
    }

    [Fact]
    public void HandlesTabsInBody()
    {
        GetPrCommentsPlugin.OneLine("col1\tcol2\tcol3", 200).Should().Be("col1 col2 col3");
    }
}
