using ECert.Data;
using ECert.Tests.Infrastructure;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

public class PublicPageCacheTests
{
    [Fact]
    public async Task Anonymous_home_is_cached_until_its_tag_is_evicted()
    {
        await using var factory = new TestAppFactory();
        var client = factory.CreateClient();

        using (var first = await client.GetAsync("/"))
        {
            var html = await first.Content.ReadAsStringAsync();
            Assert.DoesNotContain("nonce=", html);
            Assert.DoesNotContain("'nonce-", first.Headers.GetValues("Content-Security-Policy").Single());
        }

        var marker = $"CacheProbe-{Guid.NewGuid():N}";
        await factory.ExecuteRawAsync(
            $"UPDATE `SiteSettings` SET `Value` = '{marker}' WHERE `Key` = 'SiteName';");

        var cached = await client.GetStringAsync("/");
        Assert.DoesNotContain(marker, cached);

        using (var scope = factory.Services.CreateScope())
        {
            var cache = scope.ServiceProvider.GetRequiredService<IOutputCacheStore>();
            await cache.EvictByTagAsync("public-home", CancellationToken.None);
        }

        var refreshed = await client.GetStringAsync("/");
        Assert.Contains(marker, refreshed);
    }

    [Fact]
    public async Task An_EF_write_evicts_the_public_home_tag()
    {
        await using var factory = new TestAppFactory();
        var client = factory.CreateClient();

        _ = await client.GetStringAsync("/");

        var marker = $"EfCacheProbe-{Guid.NewGuid():N}";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var setting = await db.SiteSettings.SingleAsync(s => s.Key == "SiteName");
            setting.Value = marker;
            await db.SaveChangesAsync();
        }

        var refreshed = await client.GetStringAsync("/");
        Assert.Contains(marker, refreshed);
    }

    [Fact]
    public async Task A_student_cookie_bypasses_the_shared_public_cache()
    {
        await using var factory = new TestAppFactory();
        var client = factory.CreateClient();

        _ = await client.GetStringAsync("/");

        var marker = $"StudentCacheProbe-{Guid.NewGuid():N}";
        await factory.ExecuteRawAsync(
            $"UPDATE `SiteSettings` SET `Value` = '{marker}' WHERE `Key` = 'SiteName';");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", "ecert_student=not-a-real-session");
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains(marker, body);
    }
}
