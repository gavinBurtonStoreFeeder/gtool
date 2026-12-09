using Gavin.Sdk;

namespace Gavin.Lib.Slack;

public static class SlackSignedText
{
    public static SignedBody FromMarkdown(string markdown, ModelName model)
    {
        var lines = SlackMrkdwn.FromMarkdown(markdown).Split('\n').ToList();
        var last = lines.FindLastIndex(line => line.Trim().Length > 0);

        if (last >= 0)
        {
            var trimmed = lines[last].Trim();
            var unbulleted = trimmed.StartsWith(SlackMrkdwn.Bullet, StringComparison.Ordinal)
                ? trimmed[SlackMrkdwn.Bullet.Length..].Trim()
                : "";

            if (Signature.IsSignatureLine(unbulleted))
            {
                lines[last] = "- " + unbulleted;
            }
        }

        var signed = Signature.Apply(string.Join("\n", lines), model);
        return signed with { Text = signed.Text.TrimEnd() };
    }

    public static bool SameText(string stored, string sent) =>
        stored.Replace("\r\n", "\n").TrimEnd() == sent.Replace("\r\n", "\n").TrimEnd();
}
