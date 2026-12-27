using System.Globalization;
using Markdig;
using Markdig.Extensions.AutoLinks;
using Markdig.Extensions.Tables;
using Markdig.Parsers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FoxMem.Web.Components;

public sealed record ChatCode(string Language, string Text);

/// <summary>
/// Renders a reply's Markdown. Markdig only parses. Every element is created here and all reply text goes through
/// AddContent, which encodes it. Never use Markdig's HTML output or a MarkupString for model output. Links open only
/// http and https addresses.
/// </summary>
public static class ChatMarkdown
{
    private static readonly MarkdownPipeline Pipeline = CreatePipeline();

    /// <summary>
    /// Parses the reply once and returns a fragment that can be rendered again. Unsupported Markdown, such as images
    /// and other kinds of link, appears as it was written.
    /// </summary>
    public static RenderFragment Render(string text, RenderFragment<ChatCode> code)
    {
        MarkdownDocument document;
        try
        {
            document = Markdown.Parse(text, Pipeline);
        }
        catch (ArgumentException)
        {
            // Markdig rejects extremely deep nesting, which would also be unsafe to render recursively.
            return builder =>
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "class", "chat-plain");
                builder.AddContent(2, text);
                builder.CloseElement();
            };
        }

        return builder => new Writer(builder, text, code).WriteBlocks(document);
    }

    private static MarkdownPipeline CreatePipeline()
    {
        // Precise locations are needed to show unsupported inline Markdown as it was written.
        // Markdig's older table rules can lose text around a malformed table.
        var builder = new MarkdownPipelineBuilder().DisableHtml().UsePreciseSourceLocation()
            .UsePipeTables(new PipeTableOptions { UseGfmRules = true })
            .UseAutoLinks(new AutoLinkOptions
            {
                // The defaults, and the edge of a table cell.
                ValidPreviousCharacters = "*_~(|",
                // Allows http://localhost.
                AllowDomainWithoutPeriod = true,
                UseHttpsForWWWLinks = true
            });
        builder.BlockParsers.Replace<ParagraphBlockParser>(new ParagraphParser());
        return builder.Build();
    }

    private sealed class ParagraphParser : ParagraphBlockParser
    {
        public ParagraphParser()
        {
            // Otherwise a paragraph turns into a heading while the list or divider below it is still arriving.
            ParseSetextHeadings = false;
        }

        // The base method also removes link definitions such as "[1]: https://example.com" from the text.
        public override bool Close(BlockProcessor processor, Block block)
        {
            var lines = ((ParagraphBlock)block).Lines;
            if (lines.Count == 0)
            {
                // A table has taken the paragraph's text.
                return false;
            }

            for (int i = 0; i < lines.Count; i++)
            {
                lines.Lines[i].Slice.TrimStart();
            }

            lines.Lines[lines.Count - 1].Slice.TrimEnd();
            return true;
        }
    }

    private sealed class Writer
    {
        private readonly RenderTreeBuilder _builder;
        private readonly string _source;
        private readonly RenderFragment<ChatCode> _code;
        private bool _inLink;

        public Writer(RenderTreeBuilder builder, string source, RenderFragment<ChatCode> code)
        {
            _builder = builder;
            _source = source;
            _code = code;
        }

        public void WriteBlocks(ContainerBlock container, bool tight = false)
        {
            foreach (var block in container)
            {
                if (tight && block is ParagraphBlock paragraph)
                {
                    WriteInlines(paragraph.Inline);
                }
                else
                {
                    WriteBlock(block);
                }
            }
        }

        private void WriteBlock(Block block)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    // The page title is the only h1.
                    _builder.OpenElement(0, $"h{Math.Min(heading.Level + 1, 6)}");
                    WriteInlines(heading.Inline);
                    _builder.CloseElement();
                    break;
                case ParagraphBlock paragraph:
                    _builder.OpenElement(0, "p");
                    WriteInlines(paragraph.Inline);
                    _builder.CloseElement();
                    break;
                case ListBlock list:
                    WriteList(list);
                    break;
                case Table table:
                    WriteTable(table);
                    break;
                case QuoteBlock quote:
                    _builder.OpenElement(0, "blockquote");
                    WriteBlocks(quote);
                    _builder.CloseElement();
                    break;
                case ThematicBreakBlock:
                    _builder.OpenElement(0, "hr");
                    _builder.CloseElement();
                    break;
                case CodeBlock code:
                    var fence = code as FencedCodeBlock;
                    _builder.AddContent(0, _code(new ChatCode(
                        $"{fence?.Info} {fence?.Arguments}".Trim(), code.Lines.ToString())));
                    break;
                default:
                    _builder.OpenElement(0, "p");
                    WriteSource(block);
                    _builder.CloseElement();
                    break;
            }
        }

        private void WriteList(ListBlock list)
        {
            _builder.OpenElement(0, list.IsOrdered ? "ol" : "ul");
            if (list.IsOrdered && int.TryParse(list.OrderedStart, CultureInfo.InvariantCulture, out var start) && start != 1)
            {
                _builder.AddAttribute(1, "start", start);
            }

            foreach (var item in list)
            {
                _builder.OpenElement(2, "li");
                WriteBlocks((ListItemBlock)item, tight: !list.IsLoose);
                _builder.CloseElement();
            }

            _builder.CloseElement();
        }

        private void WriteTable(Table table)
        {
            // The outer element scrolls when a table is wider than the reply.
            _builder.OpenElement(0, "div");
            _builder.AddAttribute(1, "class", "chat-table");
            _builder.OpenElement(2, "table");
            foreach (var row in table.Cast<TableRow>())
            {
                _builder.OpenElement(3, "tr");
                foreach (var cell in row.Cast<TableCell>())
                {
                    _builder.OpenElement(4, row.IsHeader ? "th" : "td");
                    var alignment = table.ColumnDefinitions[cell.ColumnIndex].Alignment;
                    if (alignment is TableColumnAlign.Center or TableColumnAlign.Right)
                    {
                        _builder.AddAttribute(5, "class", alignment == TableColumnAlign.Right ? "chat-right" : "chat-center");
                    }

                    WriteBlocks(cell, tight: true);
                    _builder.CloseElement();
                }

                // Markdig leaves out cells beyond the header's width. Show their text instead of losing it.
                var extra = _source[(row.LastChild!.Span.End + 1)..(row.Span.End + 1)].Trim(' ', '\t', '|');
                if (extra.Length > 0)
                {
                    _builder.OpenElement(6, "td");
                    _builder.AddContent(7, extra);
                    _builder.CloseElement();
                }

                _builder.CloseElement();
            }

            _builder.CloseElement();
            _builder.CloseElement();
        }

        private void WriteInlines(ContainerInline? container)
        {
            if (container is null)
            {
                return;
            }

            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        _builder.AddContent(0, literal.Content.ToString());
                        break;
                    case CodeInline code:
                        _builder.OpenElement(1, "code");
                        _builder.AddContent(2, code.Content);
                        _builder.CloseElement();
                        break;
                    case EmphasisInline emphasis:
                        _builder.OpenElement(3, emphasis.DelimiterCount == 2 ? "strong" : "em");
                        WriteInlines(emphasis);
                        _builder.CloseElement();
                        break;
                    case LineBreakInline:
                        // Models often use a single new line on purpose, so keep it.
                        _builder.OpenElement(4, "br");
                        _builder.CloseElement();
                        break;
                    case HtmlEntityInline entity:
                        _builder.AddContent(5, entity.Transcoded.ToString());
                        break;
                    case DelimiterInline delimiter:
                        // An unmatched bracket contains the text that follows it.
                        _builder.AddContent(6, delimiter.ToLiteral());
                        WriteInlines(delimiter);
                        break;
                    case LinkInline { IsImage: false, FirstChild: not null } link when TryGetWebAddress(link.Url, out var address):
                        OpenLink(address);
                        if (!string.IsNullOrEmpty(link.Title))
                        {
                            _builder.AddAttribute(11, "title", link.Title);
                        }

                        _inLink = true;
                        WriteInlines(link);
                        _inLink = false;
                        _builder.CloseElement();
                        break;
                    // A link's label can contain an address, but HTML does not allow a link inside a link.
                    case AutolinkInline autolink when !_inLink && TryGetWebAddress(autolink.Url, out var address):
                        OpenLink(address);
                        _builder.AddContent(12, autolink.Url);
                        _builder.CloseElement();
                        break;
                    default:
                        WriteSource(inline);
                        break;
                }
            }
        }

        private void OpenLink(string address)
        {
            _builder.OpenElement(7, "a");
            _builder.AddAttribute(8, "href", address);
            _builder.AddAttribute(9, "target", "_blank");
            _builder.AddAttribute(10, "rel", "noreferrer");
        }

        // Returns the parsed address, not the model's text, so that the browser opens exactly what was checked.
        private static bool TryGetWebAddress(string? url, out string address)
        {
            var isWeb = Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
            address = isWeb ? uri!.AbsoluteUri : "";
            return isWeb;
        }

        private void WriteSource(MarkdownObject item) =>
            _builder.AddContent(13, _source.Substring(item.Span.Start, item.Span.Length));
    }
}
