using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end coverage for the split student profile sections. The pages are served by the real
/// host and MySQL schema; only the external message provider is captured by the test factory.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPortalProfileTests
{
    private readonly AppFixture _fixture;

    public StudentPortalProfileTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Profile_sections_render_shared_navigation_active_state_and_no_store()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الأقسام");
        var client = await SignInAsync(phone);

        var routes = new (string Path, string Marker, string OtherMarker)[]
        {
            ("/portal/profile", "البيانات الشخصية", "بياناتي"),
            ("/portal/profile/contact", "بريد الدخول", "رقم الواتساب"),
            ("/portal/profile/security", "كلمة المرور", "إدارة الجلسة")
        };

        foreach (var route in routes)
        {
            var response = await client.GetAsync(route.Path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var cacheControl = response.Headers.CacheControl?.ToString() ?? string.Empty;
            Assert.Contains("no-store", cacheControl);
            Assert.Contains("no-cache", cacheControl);
            Assert.Contains("must-revalidate", cacheControl);
            Assert.Contains(response.Headers.Pragma, p => p.Name == "no-cache");

            var html = Decode(await response.Content.ReadAsStringAsync());
            Assert.Contains(route.Marker, html);
            Assert.Contains(route.OtherMarker, html);

            // The shared navigator is rendered on every section and links to all real routes.
            Assert.Contains("data-profile-nav", html);
            var navMatch = Regex.Match(html, "<nav class=\"pt-profile-nav\".*?</nav>",
                RegexOptions.Singleline);
            Assert.True(navMatch.Success, "the shared profile navigation must render");
            var nav = navMatch.Value;
            Assert.Contains("href=\"/portal/profile\"", nav);
            Assert.Contains("href=\"/portal/profile/contact\"", nav);
            Assert.Contains("href=\"/portal/profile/security\"", nav);
            Assert.Contains("بياناتي", nav);
            Assert.Contains("التواصل والتحقق", nav);
            Assert.Contains("الأمان", nav);
            Assert.Contains("pt-profile-nav__chevron", nav);

            // Exactly the current section is marked active for assistive technology.
            var activeMatch = Regex.Match(nav, "<a[^>]*class=\"[^\"]*is-active[^\"]*\"[^>]*>");
            Assert.True(activeMatch.Success, "the current section must have an active item");
            Assert.Contains($"href=\"{route.Path}\"", activeMatch.Value);
            Assert.Contains("aria-current=\"page\"", activeMatch.Value);
        }

        var css = await client.GetStringAsync("/css/portal.css");
        Assert.Contains(".pt-profile-nav {", css);
        Assert.Contains("grid-template-columns: 1fr", css);
    }

    [Fact]
    public async Task Contact_and_security_pages_keep_their_forms_separate()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInAsync(phone);

        var contact = Decode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.Contains("/portal/profile/email/request-otp", contact);
        Assert.Contains("/portal/profile/phone/request-otp", contact);
        Assert.DoesNotContain("/portal/profile/password", contact);
        Assert.DoesNotContain("id=\"CurrentPassword\"", contact);

        var security = Decode(await client.GetStringAsync("/portal/profile/security"));
        Assert.Contains("/portal/profile/password/request-otp", security);
        Assert.Contains("data-portal-logout", security);
        Assert.DoesNotContain("/portal/profile/email/request-otp", security);
        Assert.DoesNotContain("/portal/profile/phone/request-otp", security);
        Assert.DoesNotContain("id=\"Email\"", security);
    }

    [Fact]
    public async Task Only_pending_change_requests_are_shown_in_their_section()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الطلبات");
        var client = await SignInAsync(phone);

        var cleanProfile = Decode(await client.GetStringAsync("/portal/profile"));
        Assert.DoesNotContain("طلب تعديل اسم قيد المراجعة", cleanProfile);

        var cleanContact = Decode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.DoesNotContain("طلب تغيير رقم قيد مراجعة الإدارة", cleanContact);
        Assert.Contains("id=\"PhoneAdminNew\"", cleanContact);

        await Factory.WithDbAsync(async db =>
        {
            db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
            {
                StudentId = seed.StudentId,
                Kind = StudentProfileChangeRequestKinds.Name,
                RequestedFullNameArabic = "اسم معلّق",
                Status = StudentProfileChangeRequestStatuses.Pending,
                RequestedAt = DateTime.Now
            });
            db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
            {
                StudentId = seed.StudentId,
                Kind = StudentProfileChangeRequestKinds.Phone,
                RequestedPhone = NewPhone(),
                Status = StudentProfileChangeRequestStatuses.Pending,
                RequestedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var pendingProfile = Decode(await client.GetStringAsync("/portal/profile"));
        Assert.Contains("طلب تعديل اسم قيد المراجعة", pendingProfile);

        var pendingContact = Decode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.Contains("طلب تغيير رقم قيد مراجعة الإدارة", pendingContact);
        Assert.DoesNotContain("id=\"PhoneAdminNew\"", pendingContact);

        await Factory.WithDbAsync(async db =>
        {
            var requests = await db.StudentProfileChangeRequests
                .Where(r => r.StudentId == seed.StudentId)
                .ToListAsync();
            foreach (var request in requests)
            {
                request.Status = StudentProfileChangeRequestStatuses.Approved;
                request.DecidedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return true;
        });

        var approvedProfile = Decode(await client.GetStringAsync("/portal/profile"));
        Assert.DoesNotContain("طلب تعديل اسم قيد المراجعة", approvedProfile);

        var approvedContact = Decode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.DoesNotContain("طلب تغيير رقم قيد مراجعة الإدارة", approvedContact);
    }

    [Fact]
    public async Task Service_worker_excludes_the_whole_profile_subtree_from_portal_cache()
    {
        var worker = await Factory.CreateClient().GetStringAsync("/sw.js");

        Assert.Contains("path === '/portal/profile'", worker);
        Assert.Contains("path.startsWith('/portal/profile/')", worker);
    }

    private async Task<AppClient> SignInAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var request = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier = phone });
        using var requestDoc = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        Assert.True(requestDoc.RootElement.GetProperty("success").GetBoolean());
        var token = requestDoc.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var verify = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var verifyDoc = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.True(verifyDoc.RootElement.GetProperty("success").GetBoolean());
        return client;
    }

    private static string Decode(string html) => System.Net.WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);
}
