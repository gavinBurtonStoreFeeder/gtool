using FluentAssertions;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Sdk.Tests;

public class SignatureTests
{
    [Fact]
    public void AnUnsignedBodyGetsSigned()
    {
        Signature.Apply("the answer").Should().Be("the answer\n\n- Gavin, via Claude Code\n");
    }

    [Fact]
    public void TheSignatureIsSeparatedByABlankLine()
    {
        var signed = Signature.Apply("line one\nline two");

        signed.Should().Be("line one\nline two\n\n- Gavin, via Claude Code\n");
    }

    [Theory]
    [InlineData("the answer\n\n- Gavin, via Claude Code")]
    [InlineData("the answer\n\n- Gavin, via Claude Code\n")]
    [InlineData("the answer\n\n- Gavin, via Claude Code\n\n\n")]
    [InlineData("the answer\r\n\r\n- Gavin, via Claude Code\r\n")]
    [InlineData("the answer\n\n  - Gavin, via Claude Code  ")]
    [InlineData("the answer\n\n- gavin, VIA claude code")]
    [InlineData("the answer\n\n-- Gavin, via Claude Code")]
    [InlineData("the answer\n\nGavin, via Claude Code")]
    public void AnAlreadySignedBodyIsNotSignedTwice(string body)
    {
        var signed = Signature.Apply(body);

        CountOccurrences(signed, "via Claude Code").Should().Be(1);
    }

    [Fact]
    public void ASignatureInsideAQuotedBlockDoesNotCountAsSigned()
    {
        var body = "> @neil wrote:\n> Done in abc1234.\n>\n> - Gavin, via Claude Code\n\nmy new answer";

        var signed = Signature.Apply(body);

        signed.Should().EndWith("- Gavin, via Claude Code\n");
        signed.Should().Contain("> - Gavin, via Claude Code", "the quoted one is left alone");
        CountOccurrences(signed, "via Claude Code").Should().Be(2, "one quoted, one ours");
    }

    [Fact]
    public void TrailingWhitespaceIsTidiedRatherThanSignedAround()
    {
        Signature.Apply("the answer\n\n\n   \n").Should().Be("the answer\n\n- Gavin, via Claude Code\n");
    }

    [Fact]
    public void TheSignatureUsesAPlainHyphenNotAnEmDash()
    {
        Signature.Line.Should().StartWith("- ");
        Signature.Line.Should().NotContain("—");
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            count++;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.OrdinalIgnoreCase);
        }

        return count;
    }
}
