using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the observability contract: readiness reporting, correlation-id propagation and the
/// trace id carried by RFC 7807 API failures.
/// </summary>
[Collection(AppCollection.Name)]
public class ObservabilityTests
{
    private static readonly Regex CorrelationIdPattern =
        new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);

    private readonly AppFixture _fixture;

    public ObservabilityTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Readiness_probe_reports_healthy_database()
    {
        var client = AppClient.Create(_fixture.Factory);

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", document.RootElement.GetProperty("status").GetString());
        Assert.Contains(
            document.RootElement.GetProperty("checks").EnumerateArray(),
            check => check.GetProperty("name").GetString() == "mysql");
    }

    [Fact]
    public async Task Valid_correlation_id_is_echoed()
    {
        using var client = _fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add("X-Correlation-ID", "wave2.test-123");

        using var response = await client.SendAsync(request);

        Assert.Equal("wave2.test-123", response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task Invalid_correlation_id_is_replaced()
    {
        using var client = _fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", "bad id <script>");

        using var response = await client.SendAsync(request);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.NotEqual("bad id <script>", correlationId);
        Assert.Matches(CorrelationIdPattern, correlationId);
    }

    [Fact]
    public async Task Api_problem_payload_carries_the_trace_id()
    {
        using var client = _fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/this-route-does-not-exist");
        request.Headers.Add("X-Correlation-ID", "problem.trace-1");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("problem.trace-1", document.RootElement.GetProperty("traceId").GetString());
    }
}
