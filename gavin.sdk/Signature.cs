namespace Gavin.Sdk;

/// Every comment these plugins post is a message to a human on Gavin's behalf, so it is signed.
/// The plugin owns this rather than the caller, because a signature the agent has to remember is
/// one it can forget.
public static class Signature
{
    public const string Line = "- Gavin, via Claude Code";

    private const string Wording = "Gavin, via Claude Code";

    public static string Apply(string body)
    {
        return AlreadySigned(body) ? body : $"{body.TrimEnd()}\n\n{Line}\n";
    }

    /// Looks at the last non-empty line only. A signature that appears inside a quoted block is
    /// somebody else's, or an earlier reply of ours being quoted back, so it must not count.
    private static bool AlreadySigned(string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');

        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            return line.TrimStart('-').Trim().Equals(Wording, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
