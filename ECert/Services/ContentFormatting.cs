using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ECert.Services;

/// <summary>Validate the composer's small, versioned markup format and render only known elements.</summary>
public static class ContentFormatting
{
    public const int MaxLength = 100_000;
    private const int MaxDepth = 16;

    public sealed record FormattedBody(string Markup, string Text, IHtmlContent Html);

    public static IHtmlContent Render(string? markup, string? plainText) =>
        Parse(markup)?.Html ?? new HtmlContentBuilder().Append(plainText ?? string.Empty);

    public static FormattedBody? Parse(string? markup)
    {
        if (string.IsNullOrWhiteSpace(markup) || markup.Length > MaxLength)
            return null;

        try
        {
            using var source = new StringReader(markup);
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxLength
            });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Root is not { } root || root.Name != "body-v1" || root.HasAttributes)
                return null;

            var text = new StringBuilder();
            var html = new HtmlContentBuilder();
            if (!Build(root, html, text, 0, false) || string.IsNullOrWhiteSpace(text.ToString()))
                return null;

            return new FormattedBody(root.ToString(SaveOptions.DisableFormatting), text.ToString().Trim(), html);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static bool Build(XElement parent, IHtmlContentBuilder html, StringBuilder text, int depth, bool insideLink)
    {
        if (depth > MaxDepth) return false;
        foreach (var child in parent.Nodes())
        {
            if (child is XText value)
            {
                html.Append(value.Value);
                text.Append(value.Value);
                continue;
            }
            if (child is not XElement element || element.Name.Namespace != XNamespace.None) return false;
            var name = element.Name.LocalName;
            if (name is not ("p" or "div" or "br" or "strong" or "em" or "ul" or "li" or "a")) return false;
            if (name == "li" && parent.Name != "ul") return false;
            if (parent.Name == "ul" && name != "li") return false;
            if (name == "br" && element.Nodes().Any()) return false;

            var tag = new TagBuilder(name);
            if (name == "a")
            {
                var href = (string?)element.Attribute("href");
                if (insideLink || element.Attributes().Count() != 1 ||
                    !Uri.TryCreate(href, UriKind.Absolute, out var url) ||
                    url.Scheme is not ("https" or "http") || string.IsNullOrEmpty(url.Host) || url.UserInfo.Length > 0)
                    return false;
                tag.Attributes["href"] = url.AbsoluteUri;
                tag.Attributes["rel"] = "nofollow ugc";
            }
            else if (element.HasAttributes)
            {
                return false;
            }

            if (name is "p" or "div" or "ul" or "li") BreakLine(text);
            if (!Build(element, tag.InnerHtml, text, depth + 1, insideLink || name == "a")) return false;
            if (name == "br")
            {
                tag.TagRenderMode = TagRenderMode.SelfClosing;
                text.Append('\n');
            }
            else if (name is "p" or "div" or "ul" or "li")
            {
                BreakLine(text);
            }
            html.AppendHtml(tag);
        }
        return true;
    }

    private static void BreakLine(StringBuilder text)
    {
        if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
    }
}
