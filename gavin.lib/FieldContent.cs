namespace Gavin.Lib;

public static class FieldContent
{
    public static ExpectedFormat FormatOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".md" => ExpectedFormat.MarkDown,
        ".txt" => ExpectedFormat.PlainText,
        _ => ExpectedFormat.Html,
    };

    public static string Convert(string raw, ExpectedFormat given, ExpectedFormat expected) => (given, expected) switch
    {
        (ExpectedFormat.MarkDown, ExpectedFormat.Html) => MarkdownConverter.ToHtml(raw),
        (_, ExpectedFormat.PlainText) => raw.Trim(),
        _ => raw,
    };

    public static string ConvertFile(string raw, string file, ExpectedFormat expected) =>
        Convert(raw, FormatOf(file), expected);
}
