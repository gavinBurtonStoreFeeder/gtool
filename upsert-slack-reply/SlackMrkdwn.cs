using System.Text;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Gavin.Plugins.UpsertSlackReply;

public static class SlackMrkdwn
{
    public const string Bullet = "•";

    private const string NestedIndent = "    ";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .Build();

    public static string FromMarkdown(string markdown)
    {
        var document = Markdown.Parse(markdown.Replace("\r\n", "\n"), Pipeline);

        return RenderBlocks(document, "\n\n").Trim('\n');
    }

    public static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string RenderBlocks(ContainerBlock container, string separator) =>
        string.Join(separator, container.Select(RenderBlock).Where(text => text.Length > 0));

    private static string RenderBlock(Block block) => block switch
    {
        HeadingBlock heading => "*" + RenderInlines(heading.Inline) + "*",
        ParagraphBlock paragraph => RenderInlines(paragraph.Inline),
        FencedCodeBlock fenced => Fence(fenced),
        CodeBlock code => Fence(code),
        QuoteBlock quote => string.Join("\n", RenderBlocks(quote, "\n\n").Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line)),
        ListBlock list => RenderList(list),
        ThematicBreakBlock => "---",
        LeafBlock leaf => Escape(leaf.Lines.ToString()),
        ContainerBlock container => RenderBlocks(container, "\n\n"),
        _ => "",
    };

    private static string Fence(LeafBlock code) => "```\n" + Escape(code.Lines.ToString().TrimEnd('\n')) + "\n```";

    private static string RenderList(ListBlock list)
    {
        var lines = new List<string>();
        var number = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;

        foreach (var item in list.OfType<ListItemBlock>())
        {
            var marker = list.IsOrdered ? number++ + ". " : Bullet + " ";
            var body = RenderBlocks(item, "\n").Split('\n');

            lines.Add(marker + body[0]);
            lines.AddRange(body.Skip(1).Select(line => NestedIndent + line));
        }

        return string.Join("\n", lines);
    }

    private static string RenderInlines(ContainerInline? container)
    {
        if (container is null)
        {
            return "";
        }

        var text = new StringBuilder();

        foreach (var inline in container)
        {
            text.Append(RenderInline(inline));
        }

        return text.ToString();
    }

    private static string RenderInline(Inline inline) => inline switch
    {
        LiteralInline literal => Escape(literal.Content.ToString()),
        CodeInline code => "`" + Escape(code.Content) + "`",
        LineBreakInline lineBreak => lineBreak.IsHard ? "\n" : " ",
        AutolinkInline autolink => autolink.IsEmail
            ? "<mailto:" + Escape(autolink.Url) + "|" + Escape(autolink.Url) + ">"
            : "<" + Escape(autolink.Url) + ">",
        LinkInline link => RenderLink(link),
        EmphasisInline emphasis => RenderEmphasis(emphasis),
        HtmlEntityInline entity => Escape(entity.Transcoded.ToString()),
        HtmlInline html => Escape(html.Tag),
        ContainerInline container => RenderInlines(container),
        _ => Escape(inline.ToString() ?? ""),
    };

    private static string RenderLink(LinkInline link)
    {
        var url = Escape(link.Url ?? "");
        var label = RenderInlines(link);

        if (label.Length == 0 || label == url)
        {
            return "<" + url + ">";
        }

        return label.Contains('|') ? label + " (<" + url + ">)" : "<" + url + "|" + label + ">";
    }

    private static string RenderEmphasis(EmphasisInline emphasis)
    {
        var inner = RenderInlines(emphasis);

        return (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
        {
            ('~', _) => "~" + inner + "~",
            (_, >= 2) => "*" + inner + "*",
            _ => "_" + inner + "_",
        };
    }
}
