using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the mobile contract in <c>docs/MOBILE-API.md</c> against the real application and MySQL:
/// bearer access tokens issued by the portal auth API, the portal endpoints accepting them without a
/// cookie, and the anonymous public v1 catalogue and certificate summary.
/// </summary>
[Collection(AppCollection.Name)]
public class MobileApiTests
{
    private readonly AppFixture _fixture;

    public MobileApiTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Password_login_returns_an_access_token_that_authenticates_without_a_cookie()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);

        var client = NewMobileClient();
        var login = await client.PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var loginDoc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.True(loginDoc.RootElement.GetProperty("success").GetBoolean());
        var data = loginDoc.RootElement.GetProperty("data");
        var accessToken = data.GetProperty("accessToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(accessToken));
        Assert.True(data.GetProperty("accessTokenExpiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("refreshToken").GetString()));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/portal/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var me = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var meDoc = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.True(meDoc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task An_invalid_bearer_token_is_rejected_with_401()
    {
        var client = NewMobileClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/portal/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-real-token");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task Refresh_returns_a_new_access_token_and_rotates_the_refresh_token()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);

        var client = NewMobileClient();
        var login = await client.PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var loginDoc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var loginData = loginDoc.RootElement.GetProperty("data");
        var oldRefresh = loginData.GetProperty("refreshToken").GetString()!;
        var oldAccess = loginData.GetProperty("accessToken").GetString()!;

        var refresh = await client.PostAsJsonAsync("/api/portal/auth/refresh", new { refreshToken = oldRefresh });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        using var refreshDoc = JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
        Assert.True(refreshDoc.RootElement.GetProperty("success").GetBoolean());
        var refreshData = refreshDoc.RootElement.GetProperty("data");
        var newRefresh = refreshData.GetProperty("refreshToken").GetString()!;
        var newAccess = refreshData.GetProperty("accessToken").GetString()!;

        Assert.NotEqual(oldRefresh, newRefresh);
        Assert.NotEqual(oldAccess, newAccess);
        Assert.True(refreshData.GetProperty("accessTokenExpiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/portal/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", newAccess);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(meRequest)).StatusCode);

        var replay = await NewMobileClient().PostAsJsonAsync(
            "/api/portal/auth/refresh", new { refreshToken = oldRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_every_refresh_token_for_the_student()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);

        var first = await NewMobileClient().PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var firstDoc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var firstRefresh = firstDoc.RootElement.GetProperty("data").GetProperty("refreshToken").GetString()!;

        var second = await NewMobileClient().PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var secondDoc = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        var secondRefresh = secondDoc.RootElement.GetProperty("data").GetProperty("refreshToken").GetString()!;

        var logout = await NewMobileClient().PostAsJsonAsync(
            "/api/portal/auth/logout", new { refreshToken = firstRefresh });
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);

        var replay = await NewMobileClient().PostAsJsonAsync(
            "/api/portal/auth/refresh", new { refreshToken = secondRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Student_registration_requires_bearer_and_rejects_duplicate_applications()
    {
        var (courseId, batchId) = await CreateOpenCourseAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, courseId: courseId);

        var anonymous = NewMobileClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/portal/registration/{courseId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/api/portal/applications", new
            {
                courseId,
                batchId,
                gender = "Male",
                acceptTerms = true
            })).StatusCode);

        var login = await NewMobileClient().PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var loginDoc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var accessToken = loginDoc.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;

        var client = NewMobileClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var form = await client.GetAsync($"/api/portal/registration/{courseId}");
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        using var formDoc = JsonDocument.Parse(await form.Content.ReadAsStringAsync());
        var formData = formDoc.RootElement.GetProperty("data");
        Assert.Equal(courseId, formData.GetProperty("courseId").GetInt32());
        Assert.True(formData.GetProperty("needsGender").GetBoolean());
        Assert.Contains(
            formData.GetProperty("batches").EnumerateArray(),
            item => item.GetProperty("batchId").GetInt32() == batchId);

        var apply = await client.PostAsJsonAsync("/api/portal/applications", new
        {
            courseId,
            batchId,
            gender = "Male",
            acceptTerms = true
        });
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        using var applyDoc = JsonDocument.Parse(await apply.Content.ReadAsStringAsync());
        Assert.True(applyDoc.RootElement.GetProperty("success").GetBoolean());
        var receipt = applyDoc.RootElement.GetProperty("data");
        Assert.True(receipt.GetProperty("applicationId").GetInt32() > 0);
        Assert.False(string.IsNullOrWhiteSpace(receipt.GetProperty("applicationNumber").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(receipt.GetProperty("batchCode").GetString()));

        var duplicate = await client.PostAsJsonAsync("/api/portal/applications", new
        {
            courseId,
            batchId,
            gender = "Male",
            acceptTerms = true
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Public_home_is_anonymous_and_returns_the_contract_fields()
    {
        var response = await Factory.CreateClient().GetAsync("/api/v1/public/home");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        var data = doc.RootElement.GetProperty("data");

        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("site").GetProperty("name").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("theme").GetProperty("primaryColor").GetString()));
        Assert.Equal(JsonValueKind.Array, data.GetProperty("hero").GetProperty("slides").ValueKind);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("hero").GetProperty("animatedTexts").ValueKind);
        Assert.True(data.GetProperty("stats").GetProperty("courses").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("stats").GetProperty("cards").ValueKind);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("categories").ValueKind);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("featuredCourses").ValueKind);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("latestNews").ValueKind);
        Assert.Equal(JsonValueKind.Array, data.GetProperty("instructors").ValueKind);
    }

    [Fact]
    public async Task Public_courses_list_and_detail_return_contract_fields()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var client = Factory.CreateClient();

        var list = await client.GetAsync("/api/v1/public/courses?page=1&pageSize=5");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listDoc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.True(listDoc.RootElement.GetProperty("success").GetBoolean());
        var listData = listDoc.RootElement.GetProperty("data");
        Assert.Equal(1, listData.GetProperty("page").GetInt32());
        Assert.Equal(5, listData.GetProperty("pageSize").GetInt32());
        Assert.True(listData.GetProperty("totalCount").GetInt32() > 0);
        var items = listData.GetProperty("items");
        Assert.Equal(JsonValueKind.Array, items.ValueKind);
        Assert.True(items.GetArrayLength() > 0);
        var first = items[0];
        Assert.True(first.GetProperty("id").GetInt32() > 0);
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("title").GetString()));
        Assert.True(first.TryGetProperty("finalPrice", out _));
        Assert.True(first.TryGetProperty("seatsAvailable", out _));
        Assert.True(first.TryGetProperty("hasAcceptingBatch", out _));

        var detail = await client.GetAsync($"/api/v1/public/courses/{courseId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailDoc = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.True(detailDoc.RootElement.GetProperty("success").GetBoolean());
        var course = detailDoc.RootElement.GetProperty("data");
        Assert.Equal(courseId, course.GetProperty("id").GetInt32());
        Assert.True(course.TryGetProperty("description", out _));
        Assert.Equal(JsonValueKind.Array, course.GetProperty("batches").ValueKind);
        Assert.True(course.GetProperty("batches").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Unknown_course_returns_404()
    {
        var response = await Factory.CreateClient().GetAsync("/api/v1/public/courses/2147483647");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Public_posts_list_and_detail_return_contract_fields()
    {
        var client = Factory.CreateClient();
        var list = await client.GetAsync("/api/v1/public/posts?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listDoc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.True(listDoc.RootElement.GetProperty("success").GetBoolean());
        var items = listDoc.RootElement.GetProperty("data").GetProperty("items");
        Assert.True(items.GetArrayLength() > 0);
        var first = items[0];
        Assert.True(first.GetProperty("id").GetInt32() > 0);
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("slug").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("title").GetString()));

        var slug = first.GetProperty("slug").GetString()!;
        var detail = await client.GetAsync($"/api/v1/public/posts/{Uri.EscapeDataString(slug)}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailDoc = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var post = detailDoc.RootElement.GetProperty("data");
        Assert.Equal(first.GetProperty("id").GetInt32(), post.GetProperty("id").GetInt32());
        Assert.True(post.TryGetProperty("content", out _));
    }

    [Fact]
    public async Task Public_certificate_summary_requires_the_signed_link_and_returns_contract_fields()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, withCertificate: true);
        var certificate = await Factory.WithDbAsync(db =>
            db.Certificates.AsNoTracking().FirstAsync(c => c.CertificateId == seed.CertificateId));
        var signature = ResolveSecurity().ComputeSignature(certificate.PublicId);

        var client = Factory.CreateClient();

        // A bare public id is refused: the existing verification flow only trusts signed links.
        var unsigned = await client.GetAsync($"/api/v1/public/certificates/{certificate.PublicId}");
        Assert.Equal(HttpStatusCode.BadRequest, unsigned.StatusCode);

        var response = await client.GetAsync(
            $"/api/v1/public/certificates/{certificate.PublicId}?sig={Uri.EscapeDataString(signature)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("valid").GetBoolean());
        Assert.Equal(certificate.PublicId, data.GetProperty("publicId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("studentName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("courseName").GetString()));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", data.GetProperty("issuedAt").GetString()!);
        Assert.Equal(certificate.Status, data.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("verificationUrl").GetString()));
    }

    [Fact]
    public async Task Push_device_registration_is_scoped_to_the_bearer_student_and_moves_tokens()
    {
        var firstPhone = NewPhone();
        var secondPhone = NewPhone();
        var first = await Factory.SeedPortalStudentAsync(firstPhone);
        var second = await Factory.SeedPortalStudentAsync(secondPhone);
        var token = "fcm-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

        var firstClient = NewMobileClient();
        firstClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await LoginAccessTokenAsync(firstClient, firstPhone));
        var register = await firstClient.PostAsJsonAsync("/api/portal/push-devices", new
        {
            token,
            platform = "android",
            deviceName = "Pixel test",
            appVersion = "1.0.0"
        });
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);

        var stored = await Factory.WithDbAsync(db => db.StudentPushDevices.AsNoTracking()
            .SingleAsync(d => d.Token == token));
        Assert.Equal(first.StudentId, stored.StudentId);
        Assert.True(stored.IsActive);

        var secondClient = NewMobileClient();
        secondClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await LoginAccessTokenAsync(secondClient, secondPhone));
        var moved = await secondClient.PostAsJsonAsync("/api/portal/push-devices", new
        {
            token,
            platform = "ios",
            deviceName = "iPhone test",
            appVersion = "1.0.1"
        });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var movedRow = await Factory.WithDbAsync(db => db.StudentPushDevices.AsNoTracking()
            .SingleAsync(d => d.Token == token));
        Assert.Equal(second.StudentId, movedRow.StudentId);
        Assert.Equal("ios", movedRow.Platform);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/portal/push-devices")
        {
            Content = JsonContent.Create(new { token })
        };
        var removed = await secondClient.SendAsync(delete);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.False(await Factory.WithDbAsync(db => db.StudentPushDevices.AnyAsync(d => d.Token == token)));
    }

    [Fact]
    public async Task Push_device_registration_requires_authentication_and_a_supported_platform()
    {
        var anonymous = NewMobileClient();
        var unauthenticated = await anonymous.PostAsJsonAsync("/api/portal/push-devices", new
        {
            token = "fcm-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            platform = "android"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = NewMobileClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await LoginAccessTokenAsync(client, phone));

        var badPlatform = await client.PostAsJsonAsync("/api/portal/push-devices", new
        {
            token = "fcm-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            platform = "windows"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badPlatform.StatusCode);
    }

    private async Task<string> LoginAccessTokenAsync(HttpClient client, string phone)
    {
        var login = await client.PostAsJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private Task<(int CourseId, int BatchId)> CreateOpenCourseAsync() =>
        Factory.WithDbAsync(async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var categoryId = await db.Categories.Select(c => c.CategoryId).FirstAsync();
            var instructorId = await db.Instructors.Select(i => i.InstructorId).FirstAsync();

            var course = new Course
            {
                CourseName = $"دورة موبايل {suffix}",
                CourseNameArabic = $"دورة موبايل {suffix}",
                CourseNameEnglish = $"Mobile Course {suffix}",
                CategoryId = categoryId,
                InstructorId = instructorId,
                Price = 500m,
                Status = CourseStatuses.OpenForRegistration,
                CreatedAt = DateTime.Now
            };
            db.Courses.Add(course);
            await db.SaveChangesAsync();

            var batch = new CourseBatch
            {
                CourseId = course.CourseId,
                BatchCode = $"MB-{suffix}",
                Name = "دفعة الموبايل",
                StartDate = DateTime.Today.AddDays(10),
                EndDate = DateTime.Today.AddDays(40),
                Capacity = 20,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();

            return (course.CourseId, batch.BatchId);
        });

    private HttpClient NewMobileClient()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "X-Forwarded-For", $"10.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 254)}");
        return client;
    }

    private CertificateSecurityService ResolveSecurity() =>
        Factory.Services.GetRequiredService<CertificateSecurityService>();

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);
}
