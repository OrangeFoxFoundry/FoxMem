using System.Net;
using System.Text.RegularExpressions;
using FoxMem.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FoxMem.Tests.Web;

public sealed class ChatMarkdownTests
{
    [Theory]
    [InlineData("# One\n\n###### Six", "<h2>One</h2><h6>Six</h6>")]
    [InlineData("**bold** and *italic* and `x < y`", "<p><strong>bold</strong> and <em>italic</em> and <code>x &lt; y</code></p>")]
    [InlineData("one\ntwo\r\nthree", "<p>one<br />two<br />three</p>")]
    [InlineData("- a\n  - b\n- c", "<ul><li>a<ul><li>b</li></ul></li><li>c</li></ul>")]
    [InlineData("- a\n\n- b", "<ul><li><p>a</p></li><li><p>b</p></li></ul>")]
    [InlineData("1. a\n2. b", "<ol><li>a</li><li>b</li></ol>")]
    [InlineData("3. a\n4. b", "<ol start=\"3\"><li>a</li><li>b</li></ol>")]
    [InlineData("> quoted\n\nafter", "<blockquote><p>quoted</p></blockquote><p>after</p>")]
    [InlineData("above\n\n---\n\nbelow", "<p>above</p><hr /><p>below</p>")]
    public async Task RendersSupportedMarkdown(string text, string expected)
    {
        Assert.Equal(expected, await RenderAsync(text));
    }

    [Theory]
    [InlineData("| a | b | c |\n|---|:-:|--:|\n| **1** | `x\\|y` | 3 |",
        "<tr><th>a</th><th class=\"chat-center\">b</th><th class=\"chat-right\">c</th></tr>" +
        "<tr><td><strong>1</strong></td><td class=\"chat-center\"><code>x|y</code></td><td class=\"chat-right\">3</td></tr>")]
    [InlineData("| a | b |  \r\n|---|---|  \r\n| 1 | 2 |  ", "<tr><th>a</th><th>b</th></tr><tr><td>1</td><td>2</td></tr>")]
    [InlineData("| a |\n|---|\n| 1 | extra | more |", "<tr><th>a</th></tr><tr><td>1</td><td>extra | more</td></tr>")]
    [InlineData("| a | b |\n|---|---|\n| 1 |\nbelow", "<tr><th>a</th><th>b</th></tr><tr><td>1</td><td></td></tr><tr><td>below</td><td></td></tr>")]
    [InlineData("| a |\n|---|\n| <b>x</b> [l](javascript:y) |",
        "<tr><th>a</th></tr><tr><td>&lt;b&gt;x&lt;/b&gt; [l](javascript:y)</td></tr>")]
    public async Task RendersTables(string text, string rows)
    {
        Assert.Equal($"<div class=\"chat-table\"><table>{rows}</table></div>", await RenderAsync(text));
    }

    [Fact]
    public async Task KeepsTextDirectlyAboveATable()
    {
        Assert.Equal("<p>An [unmatched<br />bracket</p><div class=\"chat-table\"><table><tr><th>a</th></tr><tr><td>1</td></tr></table></div>",
            await RenderAsync("An [unmatched\nbracket\n| a |\n|---|\n| 1 |"));
    }

    [Theory]
    [InlineData("```cs\nvar x = 1;\n\nvar y = 2;\n```", "<pre>[cs]var x = 1;\n\nvar y = 2;</pre>")]
    [InlineData("```\nstill arriving", "<pre>[]still arriving</pre>")]
    [InlineData("1. step\n   ```sh\n   ls\n   ```", "<ol><li>step<pre>[sh]ls</pre></li></ol>")]
    public async Task PassesCodeBlocksToTheTemplate(string text, string expected)
    {
        Assert.Equal(expected, await RenderAsync(text));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("before <img src=x onerror=alert(1)> after")]
    [InlineData("[click](javascript:alert(1))")]
    [InlineData("[click](JavaScript&#58;alert(1))")]
    [InlineData("[click](data:text/html,x) [click](file:///C:/x) [click](ftp://a.example)")]
    [InlineData("[click](/backup/file) [click](//a.example) [click](\\\\a.example\\x)")]
    [InlineData("<javascript:alert(1)> <a@b.example> mailto:a@b.example ftp://a.example")]
    [InlineData("[](https://a.example)")]
    [InlineData("![image](https://example.com/?q=private)")]
    [InlineData("[text][1]")]
    [InlineData("| a | b |")]
    [InlineData("~~struck~~")]
    public async Task ShowsHtmlAndUnsupportedMarkdownAsWritten(string text)
    {
        var html = await RenderAsync(text);

        Assert.Equal(["<p>", "</p>"], Tags(html));
        Assert.Equal(text, WebUtility.HtmlDecode(html[3..^4]));
    }

    [Theory]
    [InlineData("[**bold** label](https://a.example/x)", "https://a.example/x", "<strong>bold</strong> label")]
    [InlineData("[a](HTTP://A.example)", "http://a.example/", "a")]
    [InlineData("<https://a.example/x>", "https://a.example/x", "https://a.example/x")]
    [InlineData("https://a.example/x_(y)?q=1&b=2", "https://a.example/x_(y)?q=1&amp;b=2", "https://a.example/x_(y)?q=1&amp;b=2")]
    [InlineData("http://localhost:5001/chat", "http://localhost:5001/chat", "http://localhost:5001/chat")]
    [InlineData("www.a.example", "https://www.a.example/", "www.a.example")]
    [InlineData("[a](<https://a.example/\"onclick=\"x>)", "https://a.example/%22onclick=%22x", "a")]
    [InlineData("[<https://a.example>](https://b.example)", "https://b.example/", "&lt;https://a.example&gt;")]
    [InlineData("[![i](https://a.example)](https://b.example)", "https://b.example/", "![i](https://a.example)")]
    public async Task RendersWebLinks(string text, string address, string content)
    {
        Assert.Equal($"<p>{Link(address, content)}</p>", await RenderAsync(text));
    }

    [Fact]
    public async Task LeavesPunctuationOutOfAnAddress()
    {
        Assert.Equal($"<p>See ({Link("https://a.example/x", "https://a.example/x")}).</p>", await RenderAsync("See (https://a.example/x)."));
    }

    [Fact]
    public async Task KeepsTheTitleOfALink()
    {
        Assert.Equal("<p><a href=\"https://a.example/\" target=\"_blank\" rel=\"noreferrer\" title=\"&lt;t&gt;\">a</a></p>",
            await RenderAsync("[a](https://a.example \"<t>\")"));
    }

    [Fact]
    public async Task KeepsLinksInsideTheirTableCells()
    {
        var link = Link("https://a.example/x", "https://a.example/x");
        Assert.Equal($"<div class=\"chat-table\"><table><tr><th>a</th><th>b</th></tr><tr><td>{link}</td><td>{link}</td></tr></table></div>",
            await RenderAsync("| a | b |\n|---|---|\n|https://a.example/x| https://a.example/x|"));
    }

    [Fact]
    public async Task KeepsRepeatedLinkDefinitionsInPlace()
    {
        Assert.Equal($"<p>See [a][1].</p><p>[1]: {Link("https://a.example/", "https://a.example")}<br />" +
            $"[1]: {Link("https://b.example/", "https://b.example")}</p><p>End</p>",
            await RenderAsync("See [a][1].\n\n[1]: https://a.example\n[1]: https://b.example\n\nEnd"));
    }

    [Fact]
    public async Task EncodesCodeAndItsLanguage()
    {
        var html = await RenderAsync("```html\"><script>\n</code><script>alert(1)</script>\n```");

        Assert.Equal(["<pre>", "</pre>"], Tags(html));
    }

    [Fact]
    public async Task EncodesTextDecodedFromEntities()
    {
        Assert.Equal("<p>&lt;script&gt;</p>", await RenderAsync("&lt;script&gt;"));
    }

    [Theory]
    [InlineData("Some text\n-")]
    [InlineData("Some text\n=")]
    public async Task DoesNotTurnAParagraphIntoAHeadingWhileStreaming(string text)
    {
        Assert.DoesNotContain("<h", await RenderAsync(text));
    }

    [Fact]
    public async Task ShowsExtremelyNestedTextAsPlainText()
    {
        var text = new string('>', 5000) + " <b>deep</b>";

        var html = await RenderAsync(text);

        Assert.Equal(["<div class=\"chat-plain\">", "</div>"], Tags(html));
        Assert.Contains("&lt;b&gt;deep&lt;/b&gt;", html);
    }

    [Fact]
    public async Task RendersEveryPrefixOfAStreamedReply()
    {
        const string reply = "# Title\r\n\r\nSome **bold** [link](https://a.example)\r\n\r\n- a\r\n  1. b\r\n\r\n> q\r\n> [x]: y\r\n\r\n" +
            "<https://a.example> [<https://a.example>](https://b.example \"t\") www.a.example\r\n\r\n" +
            "```cs\r\nvar x = \"<b>\";\r\n```\r\n\r\n| a | b |\r\n|---|--:|\r\n| <b> | 2 |\r\n![i](j) &amp; `c`\r\n---\r\n\r\n";

        for (int length = 0; length <= reply.Length; length++)
        {
            Assert.DoesNotContain("<b>", await RenderAsync(reply[..length]));
        }
    }

    private static string Link(string address, string content) =>
        $"<a href=\"{address}\" target=\"_blank\" rel=\"noreferrer\">{content}</a>";

    private static IEnumerable<string> Tags(string html) => Regex.Matches(html, "<[^>]*>").Select(m => m.Value);

    private static async Task<string> RenderAsync(string text)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Host.Text)] = text });
            return (await renderer.RenderComponentAsync<Host>(parameters)).ToHtmlString().Replace("&#xA;", "\n");
        });
    }

    private sealed class Host : ComponentBase
    {
        [Parameter] public string Text { get; set; } = "";

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddContent(0, ChatMarkdown.Render(Text, code => inner =>
            {
                inner.OpenElement(0, "pre");
                inner.AddContent(1, $"[{code.Language}]{code.Text}");
                inner.CloseElement();
            }));
    }
}
