using FluentAssertions;
using Gavin.Sdk;
using Xunit;

namespace Gavin.Sdk.Tests;

public class ModelNameTests
{
    [Theory]
    [InlineData("claude-opus-5-5")]
    [InlineData("Claude Code")]
    [InlineData("openai/gpt-6.1_b:x")]
    [InlineData("12345678901234567890")]
    public void AValidNameIsAccepted(string raw)
    {
        var parse = ModelName.Parse(raw);

        parse.IsValid.Should().BeTrue();
        parse.Model!.Value.Should().Be(raw);
        parse.Refusal.Should().BeEmpty();
    }

    [Fact]
    public void SurroundingSpacesAreTrimmed()
    {
        ModelName.Parse("  gpt-6  ").Model!.Value.Should().Be("gpt-6");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingOrBlankNameIsRefusedSayingWhatToPass(string? raw)
    {
        var parse = ModelName.Parse(raw);

        parse.IsValid.Should().BeFalse();
        parse.Model.Should().BeNull();
        parse.Refusal.Should().Contain("model= is required").And.Contain("model=claude-opus-5-5");
    }

    [Fact]
    public void ANameOf21CharactersIsRefused()
    {
        var parse = ModelName.Parse("123456789012345678901");

        parse.IsValid.Should().BeFalse();
        parse.Refusal.Should().Contain("21 characters").And.Contain($"at most {ModelName.MaxLength}");
    }

    [Fact]
    public void TheLimitIsTwentyCharacters()
    {
        ModelName.MaxLength.Should().Be(20);
    }

    [Fact]
    public void AnEmDashIsRefused()
    {
        var parse = ModelName.Parse("claude" + EmDashGuard.EmDash + "opus");

        parse.IsValid.Should().BeFalse();
        parse.Refusal.Should().Contain("an em dash");
    }

    [Theory]
    [InlineData("claude<b>")]
    [InlineData("@channel")]
    [InlineData("café")]
    [InlineData("a\nb")]
    public void OtherCharactersAreRefused(string raw)
    {
        ModelName.Parse(raw).IsValid.Should().BeFalse();
    }

    [Fact]
    public void FromArgsReadsTheModelArgument()
    {
        ModelName.FromArgs(["repo=x", "Model=gpt-6"]).Model!.Value.Should().Be("gpt-6");
    }

    [Fact]
    public void FromArgsWithoutTheArgumentIsRefused()
    {
        ModelName.FromArgs(["repo=x"]).IsValid.Should().BeFalse();
    }
}
