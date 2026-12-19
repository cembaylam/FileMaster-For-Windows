using Markdig;

namespace FileMaster.Services;

/// <summary>Markdown to a self-contained HTML page for the preview pane (follows the system light/dark scheme).</summary>
public static class MarkdownHtml
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()   // raw HTML inside a .md file is not rendered (preview must stay inert)
        .Build();

    private const string Css = """
        <style>
        :root { color-scheme: light dark; }
        body { font: 15px/1.6 "Segoe UI", sans-serif; margin: 14px 18px; overflow-x: hidden; }
        h1, h2 { border-bottom: 1px solid #8884; padding-bottom: .25em; }
        code, pre { font-family: "Cascadia Mono", Consolas, monospace; font-size: 13px; }
        pre { background: #8882; padding: 10px 12px; border-radius: 6px; overflow-x: auto; }
        code { background: #8882; padding: 1px 4px; border-radius: 4px; } pre code { background: none; padding: 0; }
        blockquote { margin-left: 0; padding-left: 12px; border-left: 3px solid #8886; opacity: .85; }
        table { border-collapse: collapse; } th, td { border: 1px solid #8886; padding: 4px 10px; }
        img { max-width: 100%; } a { color: #4a9eff; }
        ::-webkit-scrollbar { display: none; }
        </style>
        """;

    public static string Render(string markdown) =>
        "<!doctype html><meta charset=utf-8>" + Css + "<body>" + Markdown.ToHtml(markdown, Pipeline);
}
