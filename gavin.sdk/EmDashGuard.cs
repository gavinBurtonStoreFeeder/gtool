namespace Gavin.Sdk;

public static class EmDashGuard
{
    public const string EmDash = "—";

    public static bool Contains(string text) =>
        text.Contains(EmDash, StringComparison.Ordinal);

    public static int BlockIfFound(string text, string context)
    {
        if (!Contains(text))
            return -1;

        Console.Error.WriteLine($"BLOCKED: {context} contains an em dash -- replace it and retry.");
        return 1;
    }
}
