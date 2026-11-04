using FluentAssertions;
using Gavin.Plugins.Rng;
using Xunit;

namespace Gavin.Plugins.Rng.Tests;

public class ParseTests
{
    [Fact]
    public void No_arguments_asks_for_one_default_length_hex_token()
    {
        var request = RngPlugin.Parse([]);

        request.IsValid.Should().BeTrue();
        request.Shape.Should().Be(TokenShape.Hex);
        request.Length.Should().Be(RngPlugin.DefaultLength);
        request.Count.Should().Be(1);
    }

    [Fact]
    public void Length_and_count_are_both_read()
    {
        var request = RngPlugin.Parse(["--length", "12", "--count", "5"]);

        request.IsValid.Should().BeTrue();
        request.Length.Should().Be(12);
        request.Count.Should().Be(5);
    }

    [Fact]
    public void Uuid_is_a_shape_of_its_own()
    {
        RngPlugin.Parse(["--uuid"]).Shape.Should().Be(TokenShape.Uuid);
    }

    [Fact]
    public void Words_defaults_to_the_word_count_not_the_hex_length()
    {
        var request = RngPlugin.Parse(["--words"]);

        request.Shape.Should().Be(TokenShape.Word);
        request.Length.Should().Be(RngPlugin.DefaultWordCount);
    }

    [Fact]
    public void Uuid_with_length_is_refused_because_its_length_is_fixed()
    {
        var request = RngPlugin.Parse(["--uuid", "--length", "12"]);

        request.IsValid.Should().BeFalse();
        request.UsageError.Should().Contain("fixed length");
    }

    [Fact]
    public void Two_shapes_at_once_are_refused()
    {
        RngPlugin.Parse(["--uuid", "--words"]).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("3")]
    [InlineData("65")]
    [InlineData("-8")]
    [InlineData("eight")]
    [InlineData("8.5")]
    public void A_hex_length_outside_the_range_or_not_a_whole_number_is_refused(string length)
    {
        RngPlugin.Parse(["--length", length]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void The_default_word_count_can_be_asked_for_explicitly()
    {
        var request = RngPlugin.Parse(["--words", "--length", "3"]);

        request.IsValid.Should().BeTrue();
        request.Length.Should().Be(RngPlugin.DefaultWordCount);
    }

    [Fact]
    public void Words_are_bounded_by_the_word_range_not_the_hex_range()
    {
        RngPlugin.Parse(["--words", "--length", "2"]).IsValid.Should().BeTrue();
        RngPlugin.Parse(["--words", "--length", "1"]).IsValid.Should().BeFalse();
        RngPlugin.Parse(["--words", "--length", "9"]).IsValid.Should().BeFalse();
        RngPlugin.Parse(["--words", "--length", "40"]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_hex_length_of_two_is_refused_even_though_two_words_is_allowed()
    {
        RngPlugin.Parse(["--length", "2"]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void The_range_is_applied_whichever_order_the_shape_and_length_are_given()
    {
        RngPlugin.Parse(["--length", "2", "--words"]).IsValid.Should().BeTrue();
        RngPlugin.Parse(["--length", "40", "--words"]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_refused_length_names_the_unit_it_was_measured_in()
    {
        RngPlugin.Parse(["--words", "--length", "40"]).UsageError.Should().Contain("words");
        RngPlugin.Parse(["--length", "200"]).UsageError.Should().Contain("characters");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    public void A_count_outside_the_range_is_refused(string count)
    {
        RngPlugin.Parse(["--count", count]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_flag_with_no_value_after_it_is_refused_rather_than_defaulted()
    {
        RngPlugin.Parse(["--length"]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void An_unknown_option_is_refused_and_named()
    {
        var request = RngPlugin.Parse(["--base64"]);

        request.IsValid.Should().BeFalse();
        request.UsageError.Should().Contain("--base64");
    }
}

public class GenerateTests
{
    [Fact]
    public void Hex_is_the_requested_length_and_lowercase_hex_only()
    {
        var token = RngPlugin.Generate(TokenShape.Hex, 12);

        token.Should().HaveLength(12);
        token.Should().MatchRegex("^[0-9a-f]+$");
    }

    [Fact]
    public void Uuid_parses_as_a_guid()
    {
        Guid.TryParse(RngPlugin.Generate(TokenShape.Uuid, 0), out _).Should().BeTrue();
    }

    [Fact]
    public void Words_joins_the_requested_number_with_hyphens()
    {
        RngPlugin.Generate(TokenShape.Word, 4).Split('-').Should().HaveCount(4);
    }

    [Fact]
    public void A_thousand_default_tokens_are_very_nearly_all_distinct()
    {
        var tokens = Enumerable.Range(0, 1000)
            .Select(_ => RngPlugin.Generate(TokenShape.Hex, RngPlugin.DefaultLength))
            .ToList();

        tokens.Distinct().Should().HaveCountGreaterThan(995);
    }

    [Fact]
    public void Ten_tokens_drawn_at_once_are_distinct_which_is_the_case_this_plugin_exists_for()
    {
        var tokens = Enumerable.Range(0, 10)
            .Select(_ => RngPlugin.Generate(TokenShape.Hex, RngPlugin.DefaultLength))
            .ToList();

        tokens.Distinct().Should().HaveCount(10);
    }
}
