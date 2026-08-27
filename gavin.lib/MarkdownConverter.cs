using Markdig;

namespace Gavin.Lib;

public static class MarkdownConverter
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public static string ToHtml(string markdown) =>
        Markdown.ToHtml(markdown, Pipeline);
}
