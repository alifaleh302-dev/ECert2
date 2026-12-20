using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

public sealed class StudentWorkspaceTests(StudentWorkspaceFixture fixture) : IClassFixture<StudentWorkspaceFixture>
{
    private TestAppFactory Factory => fixture.Factory;
    private static string UniqueEmail() => $"workspace-{Guid.NewGuid():N}@example.test";
    private static string Phone() => $"+9677{Random.Shared.Next(10_000_000, 99_999_999)}";
    private static string HiddenToken(string html) => WebUtility.HtmlDecode(
        Regex.Match(html, "name=\"Token\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    [Fact]
    public async Task Bulk_review_sends_only_private_setup_link_after_confirmation_and_student_still_verifies()
    {
        var email = UniqueEmail();
        var waiting = await Factory.SeedPortalStudentAsync(Phone(), email, password: null, fullName: "طالب ينتظر الإعداد");
        var ready = await Factory.SeedPortalStudentAsync(Phone(), UniqueEmail());
        var unverified = await Factory.SeedPortalStudentAsync(Phone(), password: null);
        var admin = await Admin();
        var raw = await admin.PostJsonAsync("/Students/ReviewInvitations", new { studentIds = new[] { waiting.StudentId }, bulk = true });
        Assert.Equal(HttpStatusCode.BadRequest, raw.StatusCode);
        var review = await Review(admin, true, waiting.StudentId, ready.StudentId, unverified.StudentId, waiting.StudentId);
        Assert.Equal(0, Factory.Messages.CountFor(email));
        Assert.DoesNotContain(email, review.GetRawText());
        Assert.Equal(3, review.GetProperty("rows").GetArrayLength());
        Assert.Single(review.GetProperty("rows").EnumerateArray().Where(row => row.GetProperty("eligible").GetBoolean()));
        var token = review.GetProperty("reviewToken").GetString();
        var sent = await Submit(admin, token);
        Assert.Single(sent.GetProperty("results").EnumerateArray());
        Assert.Equal(1, Factory.Messages.CountFor(email));
        var text = Factory.Messages.LastCodeFor(email)!;
        var link = new Uri(text.Split('\n').Last());
        Assert.Equal("ecert.example.test", link.Host);
        Assert.Equal("/portal/account-link", link.AbsolutePath);
        Assert.DoesNotContain(email, link.AbsoluteUri);
        Assert.Null((await Load(waiting.StudentId)).PasswordHash);
        Assert.Null((await Load(waiting.StudentId)).LastSuccessfulLoginUtc);
        await Submit(admin, token);
        Assert.Equal(1, Factory.Messages.CountFor(email));

        var student = AppClient.Create(Factory);
        var opened = await student.GetAsync(link.PathAndQuery);
        Assert.Equal("", opened.RequestMessage?.RequestUri?.Query);
        Assert.Equal(1, Factory.Messages.CountFor(email));
        Assert.Equal(HttpStatusCode.Unauthorized, (await student.GetAsync("/api/portal/me")).StatusCode);
        var verify = await student.PostFormAsync("/portal/account-link", "/portal/account-link", new Dictionary<string, string>());
        Assert.Equal("/portal/verify", verify.RequestMessage?.RequestUri?.AbsolutePath);
        var otp = Factory.Messages.LastCodeFor(email)!;
        var password = await student.PostFormAsync("/portal/verify", "/portal/verify", new Dictionary<string, string>
        {
            ["Token"] = HiddenToken(await verify.Content.ReadAsStringAsync()), ["Code"] = otp
        });
        Assert.Equal("/portal/set-password", password.RequestMessage?.RequestUri?.AbsolutePath);
        var update = await student.PostFormAsync("/portal/set-password", "/portal/set-password", new Dictionary<string, string>
        {
            ["Token"] = HiddenToken(await password.Content.ReadAsStringAsync()),
            ["NewPassword"] = TestAppFactory.PortalPassword, ["ConfirmPassword"] = TestAppFactory.PortalPassword
        });
        Assert.Equal("/portal", update.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.NotNull((await Load(waiting.StudentId)).PasswordHash);
        Assert.Null((await Load(waiting.StudentId)).LastSuccessfulLoginUtc);
        var expired = await AppClient.Create(Factory).GetAsync(link.PathAndQuery);
        Assert.Contains("هذا الرابط غير صالح", WebUtility.HtmlDecode(await expired.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Existing_account_review_resets_only_when_contact_still_matches_and_staff_can_manage()
    {
        var old = UniqueEmail();
        var seed = await Factory.SeedPortalStudentAsync(Phone(), old);
        var admin = await Admin();
        var review = await Review(admin, false, seed.StudentId);
        Assert.Equal("Reset", review.GetProperty("purpose").GetString());
        var signature = review.GetProperty("reviewToken").GetString();
        var (user, password) = await ContentTestSupport.CreateUserWithRoleAsync(fixture, AdminPermissions.ViewStudents);
        var viewer = AppClient.Create(Factory);
        await viewer.LoginAsync(user, password);
        Assert.True(AppClient.IsDenied(await viewer.PostJsonWithTokenAsync(await viewer.FetchTokenAsync("/portal/login"), "/Students/SendInvitations", new { reviewToken = signature })));
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            await db.Students.Where(s => s.StudentId == seed.StudentId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Email, UniqueEmail()).SetProperty(x => x.EmailVerifiedAt, (DateTime?)null));
        }
        var result = await Submit(admin, signature);
        Assert.Contains("أعد المراجعة", result.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.Equal(0, Factory.Messages.CountFor(old));
        Assert.True(StudentAuthService.VerifyPassword(await Load(seed.StudentId), TestAppFactory.PortalPassword));
    }

    [Fact]
    public async Task Successful_interactive_web_and_app_logins_record_source_but_refresh_and_wrong_password_do_not()
    {
        var phone = Phone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var web = AppClient.Create(Factory);
        await web.PostFormAsync("/portal/login", "/portal/login", new Dictionary<string, string>
        { ["Identifier"] = phone, ["Password"] = TestAppFactory.PortalPassword });
        var first = await Load(seed.StudentId);
        Assert.Equal("Web", first.LastSuccessfulLoginChannel);
        Assert.NotNull(first.LastSuccessfulLoginUtc);
        var app = AppClient.Create(Factory);
        var bad = await app.PostJsonAsync("/api/portal/auth/login", new { identifier = phone, password = "WrongPassword1" });
        Assert.False((await Json(bad)).GetProperty("success").GetBoolean());
        Assert.Equal(first.LastSuccessfulLoginUtc, (await Load(seed.StudentId)).LastSuccessfulLoginUtc);
        var good = await app.PostJsonAsync("/api/portal/auth/login", new { identifier = phone, password = TestAppFactory.PortalPassword });
        var ticket = (await Json(good)).GetProperty("data").GetProperty("refreshToken").GetString();
        var second = await Load(seed.StudentId);
        Assert.Equal("App", second.LastSuccessfulLoginChannel);
        Assert.True(second.LastSuccessfulLoginUtc >= first.LastSuccessfulLoginUtc);
        var refresh = await app.PostJsonAsync("/api/portal/auth/refresh", new { refreshToken = ticket });
        Assert.True((await Json(refresh)).GetProperty("success").GetBoolean());
        Assert.Equal(second.LastSuccessfulLoginUtc, (await Load(seed.StudentId)).LastSuccessfulLoginUtc);
    }

    private async Task<AppClient> Admin()
    {
        var client = AppClient.Create(Factory);
        await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        return client;
    }
    private static async Task<JsonElement> Review(AppClient admin, bool bulk, params int[] ids) =>
        await Json(await admin.PostJsonWithTokenAsync(await admin.FetchTokenAsync("/Students"), "/Students/ReviewInvitations", new { studentIds = ids, bulk }));
    private static async Task<JsonElement> Submit(AppClient admin, string? token) =>
        await Json(await admin.PostJsonWithTokenAsync(await admin.FetchTokenAsync("/Students"), "/Students/SendInvitations", new { reviewToken = token }));
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }
    private async Task<Student> Load(int id)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ECertDbContext>().Students.AsNoTracking().SingleAsync(s => s.StudentId == id);
    }
}

public sealed class StudentWorkspaceFixture : AppFixture
{
    protected override TestAppFactory CreateFactory() => new(publicBaseUrl: "https://ecert.example.test");
}
