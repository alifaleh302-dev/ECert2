using System.Text.Encodings.Web;
using ECert.Services;
using Xunit;

namespace ECert.Tests;

public class ContentFormattingTests
{
    [Fact]
    public void Text_stays_plain_for_search_while_views_render_supported_formatting()
    {
        var body = ContentFormatting.Parse("<body-v1><p>فقرة <strong>مهمة</strong> <em>اليوم</em></p><ul><li><a href=\"https://example.org/class\">ورشة</a></li></ul></body-v1>");
        Assert.NotNull(body);
        Assert.Equal("فقرة مهمة اليوم\nورشة", body.Text);
        using var html = new StringWriter();
        body.Html.WriteTo(html, HtmlEncoder.Default);
        Assert.Contains("<strong>", html.ToString());
        Assert.Contains("<em>", html.ToString());
        Assert.Contains("<ul><li>", html.ToString());
        Assert.Contains("href=\"https://example.org/class\"", html.ToString());
    }

    [Theory]
    [InlineData("<body-v1><span>Invalid element</span></body-v1>")]
    [InlineData("<body-v1><p class=\"custom\">Invalid attribute</p></body-v1>")]
    [InlineData("<body-v1><a href=\"mailto:test@example.org\">Not a web URL</a></body-v1>")]
    [InlineData("<body-v1><ul><li>Incomplete")]
    [InlineData("<body-v1><p>  </p></body-v1>")]
    public void Unsupported_or_empty_markup_never_renders_as_markup(string markup)
    {
        Assert.Null(ContentFormatting.Parse(markup));
        using var html = new StringWriter();
        ContentFormatting.Render(markup, "A < B & C").WriteTo(html, HtmlEncoder.Default);
        Assert.Equal("A &lt; B &amp; C", html.ToString());
    }
}
