using System.Text.RegularExpressions;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the nonce-based script policy on pages that render inline scripts: the header must carry
/// a per-response nonce, views must stamp their inline scripts with it, and no rendered page may
/// fall back to inline event handlers. Public output-cached pages use external scripts instead.
/// </summary>
[Collection(AppCollection.Name)]
public class CspNonceTests
{
    private static readonly Regex NoncePattern = new(@"'nonce-([^']+)'", RegexOptions.Compiled);
    private static readonly Regex InlineScriptNoncePattern =
        new("<script nonce=\"([^\"]+)\">", RegexOptions.Compiled);

    private readonly AppFixture _fixture;

    public CspNonceTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Script_src_uses_a_per_request_nonce_and_no_unsafe_inline()
    {
        var client = AppClient.Create(Factory);

        var first = await client.GetAsync("/Auth/Login");
        var firstCsp = Header(first, "Content-Security-Policy");
        var firstScriptSrc = Directive(firstCsp, "script-src");

        Assert.Contains("'nonce-", firstScriptSrc);
        Assert.DoesNotContain("'unsafe-inline'", firstScriptSrc);
        Assert.DoesNotContain("'unsafe-eval'", firstScriptSrc);
        // Styles still need inline support because style attributes cannot carry a nonce.
        Assert.Contains("'unsafe-inline'", Directive(firstCsp, "style-src"));

        var firstNonce = NoncePattern.Match(firstScriptSrc).Groups[1].Value;
        Assert.False(string.IsNullOrWhiteSpace(firstNonce));

        var second = await client.GetAsync("/Auth/Login");
        var secondNonce = NoncePattern.Match(Directive(Header(second, "Content-Security-Policy"), "script-src")).Groups[1].Value;
        Assert.NotEqual(firstNonce, secondNonce);
    }

    [Fact]
    public async Task Identified_requests_keep_the_nonce_on_cached_public_pages()
    {
        var admin = AppClient.Create(Factory);
        Assert.Equal("/Dashboard", await admin.LoginAsync("admin", TestAppFactory.AdminPassword));

        var response = await admin.GetAsync("/");
        var scriptSrc = Directive(Header(response, "Content-Security-Policy"), "script-src");

        Assert.Contains("'nonce-", scriptSrc);
    }

    [Fact]
    public async Task Rendered_inline_scripts_carry_the_response_nonce()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/Auth/Login");
        var nonce = NoncePattern.Match(Directive(Header(response, "Content-Security-Policy"), "script-src")).Groups[1].Value;
        var html = await response.Content.ReadAsStringAsync();

        var match = InlineScriptNoncePattern.Match(html);
        Assert.True(match.Success, "the page must render at least one nonced inline script");
        Assert.False(string.IsNullOrWhiteSpace(match.Groups[1].Value));
        Assert.Equal(nonce, match.Groups[1].Value);
    }

    [Fact]
    public async Task Key_pages_render_without_inline_event_handlers()
    {
        var anonymous = AppClient.Create(Factory);
        await AssertNoInlineHandlersAsync(anonymous, "/");
        await AssertNoInlineHandlersAsync(anonymous, "/Auth/Login");
        await AssertNoInlineHandlersAsync(anonymous, "/portal/login");

        var admin = AppClient.Create(Factory);
        Assert.Equal("/Dashboard", await admin.LoginAsync("admin", TestAppFactory.AdminPassword));
        foreach (var path in new[]
        {
            "/Applications",
            "/NewsManage/Create",
            "/PostsManage/Create",
            "/Instructors/Create",
            "/CategoriesManage/Create",
            "/CoursesManage/Create",
            "/HomepageManage/Slides"
        })
        {
            await AssertNoInlineHandlersAsync(admin, path);
        }
    }

    private static async Task AssertNoInlineHandlersAsync(AppClient client, string path)
    {
        var html = await client.GetStringAsync(path);
        Assert.DoesNotContain("onclick=", html);
        Assert.DoesNotContain("onchange=", html);
        Assert.DoesNotContain("onsubmit=", html);
    }

    private static string Directive(string csp, string name) =>
        csp.Split(';')
            .Select(part => part.Trim())
            .First(part => part.StartsWith(name + " ", StringComparison.Ordinal));

    private static string Header(HttpResponseMessage response, string name) =>
        string.Join(",", response.Headers.TryGetValues(name, out var values) ? values : Array.Empty<string>());
}
