using System.Text.RegularExpressions;

namespace Gavin.Plugins.PostPr;

public sealed record InlineComment(string Path, int Line, int? StartLine, string Side, string Body);

public sealed record ParsedComments(IReadOnlyList<InlineComment> Comments, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// Parses the comments file. Format is in PostPrPlugin.HelpText.
public static partial class InlineCommentFile
{
    // Only "## <path>:<digits>" opens a comment, so a quoted "## heading" stays body.
    [GeneratedRegex(@"^##\s+(?<path>\S.*?):(?<start>\d+)(?:-(?<end>\d+))?(?:\s+(?<side>LEFT|RIGHT))?\s*$")]
    private static partial Regex HeaderPattern();

    private sealed record Header(string Path, int Start, int? End, string Side, int SourceLine, bool IsValid)
    {
        public string Label => End is null ? $"{Path}:{Start}" : $"{Path}:{Start}-{End}";
    }

    public static ParsedComments Parse(string text)
    {
        var comments = new List<InlineComment>();
        var errors = new List<string>();

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        Header? current = null;
        var bodyLines = new List<string>();
        var strayReported = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var sourceLine = i + 1;
            var match = HeaderPattern().Match(line);

            if (match.Success)
            {
                Flush(current, bodyLines, comments, errors);
                current = ReadHeader(match, sourceLine, errors);
                bodyLines.Clear();
                continue;
            }

            if (current is null)
            {
                if (!strayReported && line.Trim().Length > 0)
                {
                    errors.Add($"line {sourceLine}: text before the first '## <path>:<line>' header, so this comment has nowhere to attach: \"{Truncate(line.Trim())}\"");
                    strayReported = true;
                }

                continue;
            }

            bodyLines.Add(line);
        }

        Flush(current, bodyLines, comments, errors);

        if (comments.Count == 0 && errors.Count == 0)
            errors.Add("no comments found. Each one starts with a '## <path>:<line>' header.");

        return new ParsedComments(comments, errors);
    }

    private static Header ReadHeader(Match match, int sourceLine, List<string> errors)
    {
        var path = match.Groups["path"].Value;
        var start = int.Parse(match.Groups["start"].Value);
        int? end = match.Groups["end"].Success ? int.Parse(match.Groups["end"].Value) : null;
        var side = match.Groups["side"].Success ? match.Groups["side"].Value : "RIGHT";

        var header = new Header(path, start, end, side, sourceLine, IsValid: true);

        if (start < 1)
        {
            errors.Add($"line {sourceLine}: '{header.Label}' has line number {start}. Line numbers start at 1.");
            return header with { IsValid = false };
        }

        if (end is not null && end <= start)
        {
            errors.Add($"line {sourceLine}: '{header.Label}' is not an ascending range. Write it as <first>-<last>, for example {end}-{start}.");
            return header with { IsValid = false };
        }

        return header;
    }

    private static void Flush(Header? header, List<string> bodyLines, List<InlineComment> comments, List<string> errors)
    {
        if (header is null)
            return;

        var body = Trim(bodyLines);

        // Malformed header already reported; a body error too would be noise on one mistake.
        if (!header.IsValid)
            return;

        if (body.Length == 0)
        {
            errors.Add($"line {header.SourceLine}: '{header.Label}' has no comment body under it.");
            return;
        }

        comments.Add(header.End is null
            ? new InlineComment(header.Path, header.Start, null, header.Side, body)
            : new InlineComment(header.Path, header.End.Value, header.Start, header.Side, body));
    }

    private static string Trim(List<string> bodyLines)
    {
        var first = 0;
        var last = bodyLines.Count - 1;

        while (first <= last && bodyLines[first].Trim().Length == 0)
            first++;

        while (last >= first && bodyLines[last].Trim().Length == 0)
            last--;

        return first > last ? "" : string.Join("\n", bodyLines.GetRange(first, last - first + 1));
    }

    private static string Truncate(string value) =>
        value.Length <= 60 ? value : value[..57] + "...";
}
