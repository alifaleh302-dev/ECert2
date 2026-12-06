using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ECert.Services.Options;
using ECert.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Regression tests for the security hardening pass: response headers, the JSON error contract,
/// production startup validation, development-only API docs, and the portal's origin check.
/// Everything runs against the real host and MySQL schema.
/// </summary>
[Collection(AppCollection.Name)]
public class SecurityHardeningV2Tests
{
    private readonly AppFixture _fixture;

    public SecurityHardeningV2Tests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Security_headers_are_present_on_a_normal_page()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Single(response, "X-Frame-Options"));
        Assert.Equal("strict-origin-when-cross-origin", Single(response, "Referrer-Policy"));
        // The deprecated auditor is disabled rather than enabled in block mode.
        Assert.Equal("0", Single(response, "X-XSS-Protection"));
        Assert.Equal("same-origin", Single(response, "Cross-Origin-Opener-Policy"));
        Assert.Equal("same-site", Single(response, "Cross-Origin-Resource-Policy"));
        Assert.Equal("none", Single(response, "X-Permitted-Cross-Domain-Policies"));

        var permissions = Single(response, "Permissions-Policy");
        Assert.Contains("camera=(self)", permissions);
        Assert.Contains("microphone=()", permissions);
        Assert.Contains("geolocation=()", permissions);

        var csp = Single(response, "Content-Security-Policy");
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public async Task Unknown_api_route_returns_problem_json()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/api/this-route-does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(404, document.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Not Found", document.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Unauthorized_api_call_keeps_the_json_contract()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/api/portal/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public void Hmac_validator_rejects_missing_and_short_secret_in_production()
    {
        var production = new HmacSecretOptionsValidator(new FakeHostEnvironment("Production"));

        var missing = production.Validate(null, new HmacSecretOptions { Secret = null });
        Assert.False(missing.Succeeded);
        Assert.Contains("CERT_HMAC_SECRET", missing.FailureMessage);

        var shortSecret = production.Validate(null, new HmacSecretOptions { Secret = "too-short" });
        Assert.False(shortSecret.Succeeded);
        Assert.Contains("CERT_HMAC_SECRET", shortSecret.FailureMessage);

        var strong = production.Validate(null, new HmacSecretOptions { Secret = new string('a', 32) });
        Assert.True(strong.Succeeded);

        // Development must stay permissive so local runs need no secret.
        var development = new HmacSecretOptionsValidator(new FakeHostEnvironment("Development"));
        Assert.True(development.Validate(null, new HmacSecretOptions()).Succeeded);
    }

    [Fact]
    public void Public_base_url_validator_requires_absolute_https_in_production()
    {
        var production = new PublicBaseUrlOptionsValidator(new FakeHostEnvironment("Production"));

        Assert.False(production.Validate(null, new PublicBaseUrlOptions()).Succeeded);
        Assert.False(production.Validate(null, new PublicBaseUrlOptions { PublicBaseUrl = "http://example.com" }).Succeeded);
        Assert.False(production.Validate(null, new PublicBaseUrlOptions { PublicBaseUrl = "/relative" }).Succeeded);

        var https = production.Validate(null, new PublicBaseUrlOptions { PublicBaseUrl = "https://example.com" });
        Assert.True(https.Succeeded);

        var development = new PublicBaseUrlOptionsValidator(new FakeHostEnvironment("Development"));
        Assert.True(development.Validate(null, new PublicBaseUrlOptions()).Succeeded);
    }

    [Fact]
    public void Allowed_hosts_validator_rejects_wildcard_and_empty_in_production()
    {
        var production = new AllowedHostsOptionsValidator(new FakeHostEnvironment("Production"));

        var wildcard = production.Validate(null, new AllowedHostsOptions { AllowedHosts = "*" });
        Assert.False(wildcard.Succeeded);
        Assert.Contains("AllowedHosts", wildcard.FailureMessage);

        Assert.False(production.Validate(null, new AllowedHostsOptions { AllowedHosts = " " }).Succeeded);
        Assert.True(production.Validate(null, new AllowedHostsOptions { AllowedHosts = "example.com" }).Succeeded);

        var development = new AllowedHostsOptionsValidator(new FakeHostEnvironment("Development"));
        Assert.True(development.Validate(null, new AllowedHostsOptions { AllowedHosts = "*" }).Succeeded);
    }

    [Fact]
    public async Task OpenApi_document_is_exposed_in_development()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.TryGetProperty("openapi", out _));
        Assert.True(document.RootElement.TryGetProperty("paths", out _));
    }

    [Fact]
    public async Task Scalar_ui_is_exposed_in_development()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/scalar");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Cookie_api_write_requires_same_origin_proof()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        using var client = CreateCookieClient();

        var login = await client.PostAsJsonAsync("/api/portal/auth/login",
            new { identifier = phone, password = TestAppFactory.PortalPassword });
        Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        using (var loginDoc = JsonDocument.Parse(await login.Content.ReadAsStringAsync()))
            Assert.True(loginDoc.RootElement.GetProperty("success").GetBoolean());

        var me = await client.GetAsync("/api/portal/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        // A cookie-authenticated write with no Origin and no Referer must be rejected before routing.
        var withoutSource = await client.PostAsJsonAsync("/api/portal/security-origin-probe", new { });
        Assert.Equal(HttpStatusCode.Forbidden, withoutSource.StatusCode);

        // The same request with a same-origin Origin header is allowed to reach routing (404 here).
        using var sameOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/portal/security-origin-probe")
        {
            Content = JsonContent.Create(new { })
        };
        sameOrigin.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));

        var withSource = await client.SendAsync(sameOrigin);
        Assert.NotEqual(HttpStatusCode.Forbidden, withSource.StatusCode);
    }

    [Fact]
    public async Task Staff_api_write_requires_same_origin_proof()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);

        var response = await client.PostJsonAsync("/api/courses", new
        {
            courseName = "دورة اختبار CSRF",
            categoryId = 1,
            price = 100,
            status = "Draft"
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private HttpClient CreateCookieClient()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true,
            HandleCookies = true
        });
        // Keep each test on its own rate-limit partition, exactly like AppClient does.
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "X-Forwarded-For", $"10.8.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 254)}");
        return client;
    }

    private static string Single(HttpResponseMessage response, string name) =>
        string.Join(",", response.Headers.TryGetValues(name, out var values) ? values : Array.Empty<string>());

    private static string NewPhone() =>
        $"+9677{Random.Shared.Next(10000000, 99999999)}";

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "ECert.Tests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
