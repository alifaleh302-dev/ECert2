using System.Text;
using System.Xml;
using System.Xml.Linq;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Services.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Controllers;

/// <summary>
/// Machine-readable discovery endpoints. Both are generated per request so the links follow the
/// configured canonical base URL (or the current host) instead of a hard-coded deployment domain.
/// </summary>
public class SeoController : Controller
{
    private static readonly XNamespace SitemapNamespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    private readonly ECertDbContext _db;
    private readonly IOptions<PublicBaseUrlOptions> _options;

    public SeoController(ECertDbContext db, IOptions<PublicBaseUrlOptions> options)
    {
        _db = db;
        _options = options;
    }

    [HttpGet("/sitemap.xml")]
    public async Task<IActionResult> Sitemap()
    {
        var baseUrl = StructuredData.ResolveBaseUrl(
            _options.Value.PublicBaseUrl, Request.Scheme, Request.Host.ToString());
        var now = DateTime.Now;
        var entries = new List<(string Url, DateTime? LastModified)>
        {
            ($"{baseUrl}/", null),
            ($"{baseUrl}/PublicCourses", null),
            ($"{baseUrl}/Posts", null),
            ($"{baseUrl}/Certificates/Verify", null)
        };

        var courses = await _db.Courses.AsNoTracking()
            .Where(c => c.Status != CourseStatuses.Draft && c.Status != CourseStatuses.Archived)
            .Select(c => new { c.CourseId, c.CreatedAt })
            .ToListAsync();

        foreach (var course in courses)
        {
            entries.Add(($"{baseUrl}/PublicCourses/Details/{course.CourseId}", course.CreatedAt));
        }

        var content = await _db.ContentItems.AsNoTracking()
            .Where(c => c.AudienceType == ContentAudienceTypes.All &&
                        (c.Status == ContentStatuses.Published ||
                         (c.Status == ContentStatuses.Scheduled && c.PublishAt != null)) &&
                        (c.PublishAt == null || c.PublishAt <= now) &&
                        (c.ExpireAt == null || c.ExpireAt >= now))
            .Select(c => new { c.Id, c.Slug, c.LegacyPostId, c.PublishAt, c.UpdatedAt, c.CreatedAt })
            .ToListAsync();

        foreach (var item in content)
        {
            var identifier = item.LegacyPostId?.ToString()
                ?? (string.IsNullOrWhiteSpace(item.Slug) ? item.Id.ToString() : item.Slug);
            entries.Add(($"{baseUrl}/Posts/Details/{identifier}",
                item.UpdatedAt ?? item.PublishAt ?? item.CreatedAt));
        }

        var mirroredPostIds = await _db.ContentItems.AsNoTracking()
            .Where(c => c.LegacyPostId != null)
            .Select(c => c.LegacyPostId!.Value)
            .ToListAsync();

        var legacyPosts = await _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" && p.PublishedAt != null && p.PublishedAt <= now)
            .Select(p => new { p.PostId, p.PublishedAt, p.UpdatedAt, p.CreatedAt })
            .ToListAsync();

        foreach (var post in legacyPosts.Where(p => !mirroredPostIds.Contains(p.PostId)))
        {
            entries.Add(($"{baseUrl}/Posts/Details/{post.PostId}",
                post.UpdatedAt ?? post.PublishedAt ?? post.CreatedAt));
        }

        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(SitemapNamespace + "urlset",
                entries.Select(entry => new XElement(SitemapNamespace + "url",
                    new XElement(SitemapNamespace + "loc", entry.Url),
                    entry.LastModified is DateTime lastModified
                        ? new XElement(SitemapNamespace + "lastmod", lastModified.ToString("yyyy-MM-dd"))
                        : null))));

        string xml;
        using (var stream = new MemoryStream())
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true
            };
            using (var writer = XmlWriter.Create(stream, settings))
            {
                document.Save(writer);
            }
            xml = Encoding.UTF8.GetString(stream.ToArray());
        }

        Response.Headers["Cache-Control"] = "public,max-age=3600";
        return Content(xml, "application/xml; charset=utf-8", Encoding.UTF8);
    }

    [HttpGet("/robots.txt")]
    public IActionResult Robots()
    {
        var baseUrl = StructuredData.ResolveBaseUrl(
            _options.Value.PublicBaseUrl, Request.Scheme, Request.Host.ToString());

        var body = new StringBuilder()
            .AppendLine("User-agent: *")
            .AppendLine("Allow: /")
            .AppendLine("Disallow: /Dashboard")
            .AppendLine("Disallow: /Admin")
            .AppendLine("Disallow: /Auth")
            .AppendLine("Disallow: /portal")
            .AppendLine("Disallow: /api")
            .AppendLine($"Sitemap: {baseUrl}/sitemap.xml")
            .ToString();

        Response.Headers["Cache-Control"] = "public,max-age=3600";
        return Content(body, "text/plain; charset=utf-8", Encoding.UTF8);
    }
}
