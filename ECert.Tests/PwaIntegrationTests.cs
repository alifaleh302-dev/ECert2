using System.Net;
using System.Text.Json;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// The installable-app surface: the two manifests, the service worker and offline page, the
/// Digital Asset Links template, and the per-shell hooks (manifest link, safe-area viewport and
/// install script) that make the public site, the student portal and the admin console installable.
/// Everything is fetched from the real host, so a missing static file or an unwired layout fails.
/// </summary>
[Collection(AppCollection.Name)]
public class PwaIntegrationTests
{
    private readonly AppFixture _fixture;

    public PwaIntegrationTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Student_manifest_is_served_and_configured()
    {
        var client = AppClient.Create(Factory);
        var response = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var manifest = ParseJson(await response.Content.ReadAsStringAsync());
        var root = manifest.RootElement;

        Assert.Equal("rtl", RequiredString(root, "dir"));
        Assert.Equal("ar", RequiredString(root, "lang"));
        Assert.Equal("/", RequiredString(root, "start_url"));
        Assert.Equal("/", RequiredString(root, "scope"));
        Assert.Equal("standalone", RequiredString(root, "display"));

        var icons = ReadIcons(root);
        Assert.True(icons.Any(icon => IconHasSize(icon, "192x192")),
            "the student manifest has no 192x192 icon");
        Assert.True(icons.Any(icon => IconHasSize(icon, "512x512")),
            "the student manifest has no 512x512 icon");
        Assert.True(icons.Any(icon => IconHasSize(icon, "512x512") && IconIsMaskable(icon)),
            "the student manifest has no 512x512 maskable icon");
    }

    [Fact]
    public async Task Admin_manifest_is_served_and_configured()
    {
        var client = AppClient.Create(Factory);
        var response = await client.GetAsync("/admin-manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var manifest = ParseJson(await response.Content.ReadAsStringAsync());
        var root = manifest.RootElement;

        var name = RequiredString(root, "name");
        Assert.Contains("إدارة", name);
        Assert.Contains("ECert Admin", name);

        Assert.Equal("/Admin", RequiredString(root, "start_url"));
        Assert.Equal("/", RequiredString(root, "scope"));
        Assert.Equal("standalone", RequiredString(root, "display"));

        var icons = ReadIcons(root);
        Assert.True(icons.Any(icon => IconHasSize(icon, "192x192")),
            "the admin manifest has no 192x192 icon");
        Assert.True(icons.Any(icon => IconHasSize(icon, "512x512")),
            "the admin manifest has no 512x512 icon");
        Assert.All(icons, icon => Assert.False(string.IsNullOrWhiteSpace(IconSrc(icon)),
            "the admin manifest has an icon without a src"));
    }

    [Fact]
    public async Task Service_worker_and_offline_page_are_served()
    {
        var client = AppClient.Create(Factory);

        var worker = await client.GetAsync("/sw.js");
        Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
        var workerBody = await worker.Content.ReadAsStringAsync();
        Assert.Contains("offline.html", workerBody);

        var offline = await client.GetAsync("/offline.html");
        Assert.Equal(HttpStatusCode.OK, offline.StatusCode);
        var offlineHtml = await offline.Content.ReadAsStringAsync();
        Assert.Contains("غير متصل", offlineHtml);
        AssertContainsAny(offlineHtml, "إعادة المحاولة", "حاول مرة أخرى", "retry", "href=\"/\"", "الرئيسية");
    }

    [Fact]
    public async Task Asset_links_template_is_served()
    {
        var client = AppClient.Create(Factory);
        var response = await client.GetAsync("/.well-known/assetlinks.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var document = ParseJson(body);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);

        Assert.Contains("delegate_permission/common.handle_all_urls", body);
        Assert.Contains("android_app", body);
    }

    [Fact]
    public async Task Public_layout_links_manifest_and_safe_area()
    {
        var client = AppClient.Create(Factory);
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("rel=\"manifest\"", html);
        Assert.Contains("/manifest.webmanifest", html);
        Assert.Contains("viewport-fit=cover", html);
        Assert.Contains("الرئيسية", html);
        Assert.Contains("الدورات", html);
        Assert.Contains("التحقق", html);
        Assert.Contains("بوابتي", html);
        AssertContainsAny(html, "pwa-public.js", "data-pwa-install", "pwa-install", "id=\"pwaInstall\"");
        Assert.True(html.Contains("<footer", StringComparison.OrdinalIgnoreCase), "the public page has no footer");
    }

    [Fact]
    public async Task Portal_and_admin_shells_use_their_pwa_assets()
    {
        var client = AppClient.Create(Factory);

        var portal = await client.GetAsync("/portal/login");
        Assert.Equal(HttpStatusCode.OK, portal.StatusCode);
        var portalHtml = await portal.Content.ReadAsStringAsync();
        Assert.Contains("/student-manifest.webmanifest", portalHtml);
        Assert.Contains("viewport-fit=cover", portalHtml);
        Assert.Contains("pwa-public.js", portalHtml);

        var admin = await client.GetAsync("/Auth/Login");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        var adminHtml = await admin.Content.ReadAsStringAsync();
        Assert.Contains("/admin-manifest.webmanifest", adminHtml);
        Assert.Contains("viewport-fit=cover", adminHtml);
        Assert.Contains("pwa-admin.js", adminHtml);
    }

    [Fact]
    public async Task Manifest_icons_resolve_to_served_images()
    {
        var client = AppClient.Create(Factory);

        foreach (var manifestPath in new[] { "/manifest.webmanifest", "/student-manifest.webmanifest", "/admin-manifest.webmanifest" })
        {
            using var manifest = ParseJson(await client.GetStringAsync(manifestPath));
            foreach (var icon in ReadIcons(manifest.RootElement))
            {
                var path = IconRequestPath(IconSrc(icon));
                var response = await client.GetAsync(path);
                Assert.True(response.StatusCode == HttpStatusCode.OK,
                    $"{manifestPath} references {path} but it returned {(int)response.StatusCode}");

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                Assert.True(mediaType != null && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase),
                    $"{path} is not served as an image ({(mediaType ?? "no content type")})");
            }
        }
    }

    private static JsonDocument ParseJson(string body) =>
        JsonDocument.Parse(body.TrimStart('\uFEFF', ' ', '\t', '\r', '\n'));

    private static string RequiredString(JsonElement root, string property)
    {
        Assert.True(root.TryGetProperty(property, out var value), $"manifest has no \"{property}\" property");
        Assert.Equal(JsonValueKind.String, value.ValueKind);
        return value.GetString()!;
    }

    private static List<JsonElement> ReadIcons(JsonElement manifest)
    {
        Assert.True(manifest.TryGetProperty("icons", out var icons), "manifest has no icons array");
        Assert.Equal(JsonValueKind.Array, icons.ValueKind);
        return icons.EnumerateArray().ToList();
    }

    private static bool IconHasSize(JsonElement icon, string size) =>
        icon.TryGetProperty("sizes", out var sizes) &&
        sizes.ValueKind == JsonValueKind.String &&
        sizes.GetString()!.Contains(size, StringComparison.Ordinal);

    private static bool IconIsMaskable(JsonElement icon) =>
        icon.TryGetProperty("purpose", out var purpose) &&
        purpose.ValueKind == JsonValueKind.String &&
        purpose.GetString()!.Contains("maskable", StringComparison.OrdinalIgnoreCase);

    private static string IconSrc(JsonElement icon) =>
        icon.TryGetProperty("src", out var src) && src.ValueKind == JsonValueKind.String
            ? src.GetString() ?? string.Empty
            : string.Empty;

    private static string IconRequestPath(string src)
    {
        if (src.StartsWith("~/", StringComparison.Ordinal))
            return "/" + src[2..];
        if (Uri.TryCreate(src, UriKind.Absolute, out var absolute))
            return absolute.PathAndQuery;
        return src.StartsWith('/') ? src : "/" + src;
    }

    private static void AssertContainsAny(string html, params string[] needles) =>
        Assert.True(needles.Any(needle => html.Contains(needle, StringComparison.OrdinalIgnoreCase)),
            $"none of the expected markers was found: {string.Join(", ", needles)}");
}
