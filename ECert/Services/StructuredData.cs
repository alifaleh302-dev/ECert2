using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ECert.Models;

namespace ECert.Services;

/// <summary>
/// Builds schema.org JSON-LD for the public pages. The output is a JSON string that Razor emits
/// inside a <c>script type="application/ld+json"</c> data block; the default encoder escapes
/// HTML-sensitive characters so the value cannot close the surrounding element.
/// </summary>
public static class StructuredData
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Default
    };

    /// <summary>
    /// Uses the configured canonical base URL when it is an absolute HTTP(S) address, otherwise the
    /// current request's scheme and host. The trailing slash is removed so callers can append paths.
    /// </summary>
    public static string ResolveBaseUrl(string? configured, string scheme, string host)
    {
        var value = configured?.Trim();
        if (!string.IsNullOrEmpty(value) &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return value.TrimEnd('/');
        }

        return $"{scheme}://{host}".TrimEnd('/');
    }

    /// <summary>Turns a site-relative asset path into an absolute URL, or null when it is unusable.</summary>
    public static string? AbsoluteUrl(string baseUrl, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Scheme is "http" or "https" ? uri.ToString() : null;

        return $"{baseUrl.TrimEnd('/')}/{value.TrimStart('/')}";
    }

    /// <summary>Maps the configured currency to an ISO 4217 code, defaulting to the Yemeni rial.</summary>
    public static string CurrencyCode(string? currencyNameOrSymbol)
    {
        var value = currencyNameOrSymbol?.Trim() ?? string.Empty;
        if (value.Length == 3 && value.All(char.IsAsciiLetter))
            return value.ToUpperInvariant();

        return value switch
        {
            "ر.س" or "ريال سعودي" => "SAR",
            "د.إ" or "درهم إماراتي" => "AED",
            "دولار" or "دولار أمريكي" => "USD",
            _ => "YER"
        };
    }

    public static string EducationalOrganization(
        string name,
        string url,
        string? logoUrl,
        string? telephone,
        string? email,
        string? address,
        IEnumerable<string> sameAs)
    {
        var node = new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "EducationalOrganization",
            ["name"] = name,
            ["url"] = url
        };

        if (!string.IsNullOrWhiteSpace(logoUrl)) node["logo"] = logoUrl;
        if (!string.IsNullOrWhiteSpace(address))
        {
            node["address"] = new JsonObject
            {
                ["@type"] = "PostalAddress",
                ["streetAddress"] = address,
                ["addressCountry"] = "YE"
            };
        }

        if (!string.IsNullOrWhiteSpace(telephone) || !string.IsNullOrWhiteSpace(email))
        {
            var contact = new JsonObject { ["@type"] = "ContactPoint", ["contactType"] = "customer service" };
            if (!string.IsNullOrWhiteSpace(telephone)) contact["telephone"] = telephone;
            if (!string.IsNullOrWhiteSpace(email)) contact["email"] = email;
            node["contactPoint"] = contact;
        }

        var links = sameAs
            .Where(link => Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
                           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Distinct()
            .ToList();
        if (links.Count > 0)
        {
            var array = new JsonArray();
            foreach (var link in links) array.Add(link);
            node["sameAs"] = array;
        }

        return node.ToJsonString(Options);
    }

    public static string Course(Course course, string url, string? imageUrl,
        string organizationName, string organizationUrl, string currencyCode)
    {
        var node = new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Course",
            ["name"] = string.IsNullOrWhiteSpace(course.CourseNameArabic)
                ? course.CourseNameEnglish
                : course.CourseNameArabic,
            ["url"] = url,
            ["inLanguage"] = "ar",
            ["provider"] = new JsonObject
            {
                ["@type"] = "EducationalOrganization",
                ["name"] = organizationName,
                ["url"] = organizationUrl
            },
            ["offers"] = new JsonObject
            {
                ["@type"] = "Offer",
                ["price"] = course.FinalPrice,
                ["priceCurrency"] = currencyCode,
                ["availability"] = "https://schema.org/InStock",
                ["url"] = url
            }
        };

        if (!string.IsNullOrWhiteSpace(course.CourseNameEnglish))
            node["alternateName"] = course.CourseNameEnglish;
        if (!string.IsNullOrWhiteSpace(course.ShortDescription))
            node["description"] = course.ShortDescription;
        else if (!string.IsNullOrWhiteSpace(course.FullDescription))
            node["description"] = course.FullDescription;
        if (!string.IsNullOrWhiteSpace(imageUrl)) node["image"] = imageUrl;
        if (!string.IsNullOrWhiteSpace(course.Category?.CategoryName))
            node["educationalLevel"] = course.Category.CategoryName;

        return node.ToJsonString(Options);
    }

    public static string BreadcrumbList(IEnumerable<(string Name, string Url)> items)
    {
        var elements = new JsonArray();
        var position = 1;
        foreach (var item in items)
        {
            elements.Add(new JsonObject
            {
                ["@type"] = "ListItem",
                ["position"] = position++,
                ["name"] = item.Name,
                ["item"] = item.Url
            });
        }

        var node = new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = elements
        };

        return node.ToJsonString(Options);
    }
}
