using FluentAssertions;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Sdk.Tests;

public class SignatureTests
{
    private static readonly ModelName Opus = ModelName.Parse("claude-opus-5-5").Model!;

    [Fact]
    public void AnUnsignedBodyIsSignedWithTheModelName()
    {
        var signed = Signature.Apply("the answer", Opus);

        signed.Text.Should().Be("the answer\n\n- Gavin, via claude-opus-5-5\n");
        signed.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void LineForNamesTheModel()
    {
        Signature.LineFor(Opus).Should().Be("- Gavin, via claude-opus-5-5");
    }

    [Fact]
    public void TheSignatureIsSeparatedByABlankLine()
    {
        Signature.Apply("line one\nline two", Opus).Text
            .Should().Be("line one\nline two\n\n- Gavin, via claude-opus-5-5\n");
    }

    [Theory]
    [InlineData("the answer\n\n- Gavin, via claude-opus-5-5")]
    [InlineData("the answer\n\n- Gavin, via claude-opus-5-5\n")]
    [InlineData("the answer\n\n- Gavin, via claude-opus-5-5\n\n\n")]
    [InlineData("the answer\r\n\r\n- Gavin, via claude-opus-5-5\r\n")]
    [InlineData("the answer\n\n  - Gavin, via claude-opus-5-5  ")]
    [InlineData("the answer\n\n- gavin, VIA Claude-Opus-5-5")]
    [InlineData("the answer\n\n-- Gavin, via claude-opus-5-5")]
    [InlineData("the answer\n\nGavin, via claude-opus-5-5")]
    public void ABodySignedWithTheSameModelIsNotSignedTwice(string body)
    {
        var signed = Signature.Apply(body, Opus);

        signed.Text.Should().Be(body);
        signed.Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the answer\n\n- Gavin, via Claude Code\n", "Claude Code")]
    [InlineData("the answer\n\n-- Gavin, via gpt-6\n", "gpt-6")]
    public void ABodySignedWithAnotherModelIsLeftAloneAndWarned(string body, string otherModel)
    {
        var signed = Signature.Apply(body, Opus);

        signed.Text.Should().Be(body);
        signed.Warnings.Should().ContainSingle()
            .Which.Should().Contain(otherModel).And.Contain("model=claude-opus-5-5");
    }

    [Fact]
    public void ASignatureInsideAQuotedBlockDoesNotCountAsSigned()
    {
        var body = "> @neil wrote:\n> Done in abc1234.\n>\n> - Gavin, via Claude Code\n\nmy new answer";

        var signed = Signature.Apply(body, Opus);

        signed.Text.Should().EndWith("my new answer\n\n- Gavin, via claude-opus-5-5\n");
        signed.Text.Should().Contain("> - Gavin, via Claude Code", "the quoted one is left alone");
        signed.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void TrailingWhitespaceIsTidiedRatherThanSignedAround()
    {
        Signature.Apply("the answer\n\n\n   \n", Opus).Text
            .Should().Be("the answer\n\n- Gavin, via claude-opus-5-5\n");
    }

    [Fact]
    public void TheSignatureUsesAPlainHyphenNotAnEmDash()
    {
        Signature.LineFor(Opus).Should().StartWith("- ").And.NotContain(EmDashGuard.EmDash);
    }

    [Theory]
    [InlineData("- Gavin, via claude-opus-5-5", true)]
    [InlineData("-- Gavin, via anything at all", true)]
    [InlineData("Gavin, via x", true)]
    [InlineData("- Gavin, via", false)]
    [InlineData("> - Gavin, via Claude Code", false)]
    [InlineData("the answer", false)]
    public void IsSignatureLineRecognisesAnyModel(string line, bool expected)
    {
        Signature.IsSignatureLine(line).Should().Be(expected);
    }
}
