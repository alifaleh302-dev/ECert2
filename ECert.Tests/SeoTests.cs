using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ECert.Models;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the public discovery surface: a generated sitemap, a robots file that points at it, and
/// schema.org JSON-LD that stays valid and cannot smuggle executable script past the CSP nonce rule.
/// </summary>
[Collection(AppCollection.Name)]
public class SeoTests
{
    private static readonly XNamespace SitemapNs = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly Regex JsonLdPattern = new(
        "<script type=\"application/ld\\+json\">(.*?)</script>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ScriptTagPattern = new(
        "<script[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly AppFixture _fixture;

    public SeoTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Sitemap_lists_public_courses_posts_and_the_verification_page()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة خريطة {Guid.NewGuid():N}"[..30]);
        var slug = $"sitemap-{Guid.NewGuid():N}";
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, ContentTestSupport.Unique("خبر الخريطة"), item =>
        {
            item.Slug = slug;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddMinutes(-5);
            item.ExpireAt = null;
        });

        var client = AppClient.Create(_fixture.Factory);
        var response = await client.GetAsync("/sitemap.xml");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.Public);
        Assert.Equal(3600, response.Headers.CacheControl?.MaxAge?.TotalSeconds);

        var document = XDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(SitemapNs + "urlset", document.Root?.Name);

        var paths = document.Descendants(SitemapNs + "loc")
            .Select(element => new Uri(element.Value).AbsolutePath)
            .ToList();

        Assert.Contains("/", paths);
        Assert.Contains("/PublicCourses", paths);
        Assert.Contains("/Posts", paths);
        Assert.Contains("/Certificates/Verify", paths);
        Assert.Contains($"/PublicCourses/Details/{courseId}", paths);
        Assert.Contains($"/Posts/Details/{slug}", paths);
    }

    [Fact]
    public async Task Robots_file_points_at_the_generated_sitemap()
    {
        var client = AppClient.Create(_fixture.Factory);
        var response = await client.GetAsync("/robots.txt");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.Public);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("User-agent: *", body);
        Assert.Contains("Disallow: /Admin", body);
        Assert.Contains("Sitemap: http://localhost/sitemap.xml", body);
    }

    [Fact]
    public async Task Home_page_emits_valid_educational_organization_json_ld()
    {
        var client = AppClient.Create(_fixture.Factory);
        var html = await client.GetStringAsync("/");

        var blocks = ExtractJsonLd(html);
        var organization = blocks.Single(block =>
            block.RootElement.GetProperty("@type").GetString() == "EducationalOrganization");

        Assert.Equal("https://schema.org", organization.RootElement.GetProperty("@context").GetString());
        Assert.False(string.IsNullOrWhiteSpace(organization.RootElement.GetProperty("name").GetString()));
        Assert.StartsWith("http://localhost", organization.RootElement.GetProperty("url").GetString());

        AssertNonExecutableScriptsOnly(html);
    }

    [Fact]
    public async Task Course_details_emit_course_and_breadcrumb_json_ld()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة بيانات منظمة {Guid.NewGuid():N}"[..34]);
        var client = AppClient.Create(_fixture.Factory);
        var html = await client.GetStringAsync($"/PublicCourses/Details/{courseId}");

        var blocks = ExtractJsonLd(html);
        var course = blocks.Single(block =>
            block.RootElement.GetProperty("@type").GetString() == "Course");
        Assert.Contains($"/PublicCourses/Details/{courseId}",
            course.RootElement.GetProperty("url").GetString());
        Assert.Equal("YER", course.RootElement
            .GetProperty("offers").GetProperty("priceCurrency").GetString());

        var breadcrumb = blocks.Single(block =>
            block.RootElement.GetProperty("@type").GetString() == "BreadcrumbList");
        var items = breadcrumb.RootElement.GetProperty("itemListElement");
        Assert.Equal(3, items.GetArrayLength());
        Assert.Equal("ListItem", items[0].GetProperty("@type").GetString());
        Assert.Equal(1, items[0].GetProperty("position").GetInt32());

        AssertNonExecutableScriptsOnly(html);
    }

    [Fact]
    public async Task Course_list_emits_breadcrumb_json_ld()
    {
        var client = AppClient.Create(_fixture.Factory);
        var html = await client.GetStringAsync("/PublicCourses");

        var blocks = ExtractJsonLd(html);
        var breadcrumb = blocks.Single(block =>
            block.RootElement.GetProperty("@type").GetString() == "BreadcrumbList");
        Assert.Equal(2, breadcrumb.RootElement.GetProperty("itemListElement").GetArrayLength());
    }

    private static List<JsonDocument> ExtractJsonLd(string html) =>
        JsonLdPattern.Matches(html)
            .Select(match => JsonDocument.Parse(match.Groups[1].Value))
            .ToList();

    /// <summary>
    /// Every script tag is either external, non-executable data (JSON-LD), or carries the CSP nonce.
    /// A new inline executable block without the nonce would be silently blocked in production.
    /// </summary>
    private static void AssertNonExecutableScriptsOnly(string html)
    {
        foreach (Match match in ScriptTagPattern.Matches(html))
        {
            var tag = match.Value;
            if (tag.Contains("src=", StringComparison.OrdinalIgnoreCase)) continue;
            if (tag.Contains("application/ld+json", StringComparison.OrdinalIgnoreCase)) continue;
            Assert.Contains("nonce=", tag, StringComparison.OrdinalIgnoreCase);
        }
    }
}
