using FluentAssertions;
using Gavin.Plugins.Throttle;
using Xunit;

namespace Throttle.Tests;

public sealed class ThrottleTests
{
    [Theory]
    [InlineData("1")]
    [InlineData("30")]
    [InlineData("600")]
    public void ParseWait_WithWholeSecondsInRange_IsValidAndUnclamped(string argument)
    {
        var wait = ThrottlePlugin.ParseWait([argument]);

        wait.IsValid.Should().BeTrue();
        wait.Seconds.Should().Be(int.Parse(argument));
        wait.WasClamped.Should().BeFalse();
    }

    [Fact]
    public void ParseWait_AtTheMaximum_IsValidAndUnclamped()
    {
        var wait = ThrottlePlugin.ParseWait([ThrottlePlugin.MaxSeconds.ToString()]);

        wait.IsValid.Should().BeTrue();
        wait.Seconds.Should().Be(ThrottlePlugin.MaxSeconds);
        wait.WasClamped.Should().BeFalse();
    }

    [Fact]
    public void ParseWait_AboveTheMaximum_ClampsRatherThanRefusing()
    {
        var wait = ThrottlePlugin.ParseWait([(ThrottlePlugin.MaxSeconds + 1).ToString()]);

        wait.IsValid.Should().BeTrue();
        wait.Seconds.Should().Be(ThrottlePlugin.MaxSeconds);
        wait.WasClamped.Should().BeTrue();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+30")]
    [InlineData("1.5")]
    [InlineData(" 30")]
    [InlineData("30 ")]
    [InlineData("thirty")]
    [InlineData("")]
    [InlineData("30s")]
    public void ParseWait_WithAnythingOtherThanAWholeNumberOfSeconds_IsInvalid(string argument)
    {
        ThrottlePlugin.ParseWait([argument]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ParseWait_WithNoArguments_IsInvalid()
    {
        ThrottlePlugin.ParseWait([]).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ParseWait_WithMoreThanOneArgument_IsInvalid()
    {
        ThrottlePlugin.ParseWait(["30", "60"]).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_WithAUsageError_ReturnsTwoWithoutWaiting()
    {
        var startedUtc = DateTime.UtcNow;

        var exitCode = await new ThrottlePlugin().RunAsync(["not-a-number"]);

        exitCode.Should().Be(2);
        (DateTime.UtcNow - startedUtc).Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task RunAsync_WithAWholeNumberOfSeconds_WaitsThatLongAndReturnsZero()
    {
        var startedUtc = DateTime.UtcNow;

        var exitCode = await new ThrottlePlugin().RunAsync(["1"]);

        exitCode.Should().Be(0);
        (DateTime.UtcNow - startedUtc).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900));
    }
}
