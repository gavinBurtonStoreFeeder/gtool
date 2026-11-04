using System.Globalization;
using Gavin.Sdk;

namespace Gavin.Plugins.Throttle;

public sealed record RequestedWait(bool IsValid, int Seconds, bool WasClamped)
{
    public static readonly RequestedWait Invalid = new(false, 0, false);
}

public sealed class ThrottlePlugin : IGavinPlugin
{
    public const int MinSeconds = 1;
    public const int MaxSeconds = 3600;

    public string Command => "throttle";

    public string Description => "Pace an agent loop by waiting a whole number of seconds";

    public string HelpText => $"""
        Usage: gavin throttle <seconds>

        Waits for <seconds>, then prints the window it covered. An agent loop
        uses it to pace itself: one unit of work in the foreground, a throttle,
        the next unit. The wait holds until it returns, so nothing re-enters
        while work is still in flight.

        <seconds> is a whole number from {MinSeconds} to {MaxSeconds}. A larger
        request is clamped to {MaxSeconds} and says so on stdout, rather than
        being refused, so a loop asking for an absurd wait still makes progress.
        A missing argument, a decimal, a negative, a signed or space-padded
        number, or more than one argument is a usage error.

        Times are printed in UTC as HH:mm:ss.

        Exit codes:
          0  the wait was served
          2  usage error, nothing was waited
        """;

    public async Task<int> RunAsync(string[] args)
    {
        var wait = ParseWait(args);

        if (!wait.IsValid)
        {
            Console.Error.WriteLine($"Usage: gavin throttle <seconds>  ({MinSeconds} to {MaxSeconds}, whole numbers only)");
            return 2;
        }

        if (wait.WasClamped)
            Console.WriteLine($"throttle: clamping to {MaxSeconds}s");

        var startedUtc = DateTime.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(wait.Seconds));
        var finishedUtc = DateTime.UtcNow;

        Console.WriteLine($"throttled {wait.Seconds}s ({startedUtc:HH:mm:ss} -> {finishedUtc:HH:mm:ss})");
        return 0;
    }

    public static RequestedWait ParseWait(string[] args)
    {
        if (args.Length != 1)
            return RequestedWait.Invalid;

        if (!int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var requested))
            return RequestedWait.Invalid;

        if (requested < MinSeconds)
            return RequestedWait.Invalid;

        return requested > MaxSeconds
            ? new RequestedWait(true, MaxSeconds, true)
            : new RequestedWait(true, requested, false);
    }
}
