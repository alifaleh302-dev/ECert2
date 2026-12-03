using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Integration coverage for the offline-first student portal: the JSON snapshot, the
/// category-aware notices/recommendations, the PWA shell/manifest, and the persistent
/// portal session that lands on the student home.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPortalOfflineTests
{
    private readonly AppFixture _fixture;

    public StudentPortalOfflineTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Offline_snapshot_returns_every_portal_section_scoped_to_the_student()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب المزامنة",
            courseId: setup.CourseAId, invoiceTotal: 1000m, invoicePaid: 400m, withCertificate: true);
        var noticeIds = await AddNotificationAndPostAsync(phone, setup.CategoryName);

        var client = await SignInAsync(phone);
        var response = await client.GetAsync("/api/portal/offline-snapshot");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        var data = root.GetProperty("data");

        Assert.Equal(seed.StudentId, data.GetProperty("studentId").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("studentNumber").GetString()));
        Assert.True(data.GetProperty("generatedAt").GetDateTime() <= DateTime.Now.AddMinutes(1));

        var dashboard = data.GetProperty("dashboard");
        Assert.Equal("طالب المزامنة", dashboard.GetProperty("profile").GetProperty("fullName").GetString());
        Assert.True(dashboard.GetProperty("courses").GetArrayLength() >= 1);
        Assert.True(dashboard.GetProperty("notifications").GetArrayLength() >= 1);
        Assert.True(dashboard.GetProperty("news").GetArrayLength() >= 2);
        Assert.True(dashboard.GetProperty("unreadNotifications").GetInt32() >= 1);

        var courses = data.GetProperty("courses");
        Assert.Contains(courses.EnumerateArray(), c => c.GetProperty("registrationId").GetInt32() == seed.RegistrationId);
        Assert.Equal(1, data.GetProperty("certificates").GetArrayLength());
        Assert.Equal(1, data.GetProperty("invoices").GetArrayLength());

        var notifications = data.GetProperty("notifications").EnumerateArray().ToList();
        var reminder = notifications.FirstOrDefault(n =>
            n.GetProperty("notificationId").GetInt32() == noticeIds.NotificationId);
        Assert.NotEqual(default, reminder);
        Assert.True(reminder.GetProperty("isImportant").GetBoolean());
        Assert.False(reminder.GetProperty("isRead").GetBoolean());

        var news = data.GetProperty("news").EnumerateArray().ToList();
        var postIndex = news.FindIndex(n => n.GetProperty("id").GetString() == $"p:{noticeIds.PostId}");
        var generalIndex = news.FindIndex(n => n.GetProperty("id").GetString() == $"p:{noticeIds.GeneralPostId}");
        Assert.True(postIndex >= 0, "the published category post must be in the snapshot");
        Assert.True(generalIndex >= 0, "the general news post must be in the snapshot");
        Assert.True(postIndex < generalIndex,
            "a post matching the student's course category must outrank unrelated news");

        var recommendations = data.GetProperty("recommendations").EnumerateArray().ToList();
        Assert.Contains(recommendations, c => c.GetProperty("courseId").GetInt32() == setup.CourseBId);
        Assert.DoesNotContain(recommendations, c => c.GetProperty("courseId").GetInt32() == setup.CourseAId);
    }

    [Fact]
    public async Task Portal_index_renders_notices_recommendations_and_offline_hooks()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الواجهة",
            courseId: setup.CourseAId, invoiceTotal: 500m, invoicePaid: 0m);
        await AddNotificationAndPostAsync(phone, setup.CategoryName);

        var client = await SignInAsync(phone);
        var html = Decode(await client.GetStringAsync("/portal"));

        // Personal notifications and editorial news are separate spaces on the overview.
        Assert.Contains("مركز الإشعارات", html);
        Assert.Contains("آخر الأخبار", html);
        Assert.DoesNotContain("الإشعارات والأخبار", html);
        Assert.Contains("data-unread-count=", html);
        Assert.Contains("pt-bell", html);
        Assert.Contains("href=\"/portal/notifications\"", html);
        Assert.Contains("href=\"/portal/events\"", html);

        // The overview is a summary; filtering lives on the dedicated list pages.
        Assert.DoesNotContain("data-portal-filter-scope=", html);
        Assert.DoesNotContain("دورات مقترحة لك", html);
        Assert.Contains("دورات جديدة ومقترحة", html);

        Assert.Contains("portalOfflineBanner", html);
        Assert.Contains("portal-offline.js", html);
        Assert.Contains("student-manifest.webmanifest", html);
        Assert.Contains("data-student-id=", html);

        // Events must be reachable from the mobile app bar, not just the desktop tab strip.
        var bottomNavStart = html.IndexOf("pt-bottom-nav", StringComparison.Ordinal);
        Assert.True(bottomNavStart >= 0, "the portal has no mobile bottom navigation");
        var bottomNav = html[bottomNavStart..];
        bottomNav = bottomNav[..bottomNav.IndexOf("</nav>", StringComparison.Ordinal)];
        Assert.Contains(">الأحداث<", bottomNav);

        // The portal is an independent student workspace: no visitor-home link.
        Assert.DoesNotContain("href=\"/\"", html);
        Assert.DoesNotContain(">الرئيسية<", html);
        Assert.DoesNotContain("PublicCourses", html);
    }

    [Fact]
    public async Task Portal_shell_is_self_contained_and_explains_network_only_actions()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الموارد");

        var client = await SignInAsync(phone);
        var html = Decode(await client.GetStringAsync("/portal"));

        // Offline must not depend on a CDN or Google Fonts: the shell owns every asset it needs.
        Assert.Contains("/css/portal-fonts.css", html);
        Assert.Contains("/lib/bootstrap/bootstrap.rtl.min.css", html);
        Assert.DoesNotContain("fonts.googleapis.com", html);
        Assert.DoesNotContain("cdn.jsdelivr.net/npm/bootstrap", html);

        // Accessibility and offline affordances are part of the shell, not individual pages.
        Assert.Contains("pt-skip", html);
        Assert.Contains("id=\"portalMain\"", html);
        Assert.Contains("id=\"portalOfflineToast\"", html);
        Assert.Contains("role=\"alert\"", html);

        var worker = await client.GetStringAsync("/sw.js");
        Assert.Contains("'/fonts/'", worker);
        Assert.Contains("isPortalAuthPath", worker);
        Assert.Contains("networkFirstPortalPage", worker);

        var offlineScript = await client.GetStringAsync("/js/portal-offline.js");
        Assert.Contains("data-requires-network", offlineScript);
        Assert.Contains("يتطلب هذا الإجراء اتصالاً بالإنترنت", offlineScript);
        Assert.Contains("data-portal-logout", offlineScript);
    }

    [Fact]
    public async Task Student_manifest_and_service_worker_cover_portal_offline()
    {
        var client = AppClient.Create(Factory);

        var manifest = await client.GetStringAsync("/student-manifest.webmanifest");
        Assert.Contains("\"start_url\": \"/portal\"", manifest);
        Assert.Contains("\"scope\": \"/portal\"", manifest);
        Assert.Contains("\"dir\": \"rtl\"", manifest);

        var worker = await client.GetStringAsync("/sw.js");
        Assert.Contains("ecert-portal-v2", worker);
        Assert.Contains("/api/portal/", worker);
        Assert.Contains("networkFirstPortalPage", worker);
        Assert.Contains("deletePortalCaches", worker);
        Assert.Contains("PORTAL_SESSION_EXPIRED", worker);
        Assert.Contains("PORTAL_HTML_MAX_AGE_MS", worker);

        var offlineScript = await client.GetStringAsync("/js/portal-offline.js");
        Assert.Contains("offline-snapshot", offlineScript);
        Assert.Contains("data-portal-filter-scope", offlineScript);
        Assert.Contains("data-portal-logout", offlineScript);
        Assert.Contains("indexedDB", offlineScript);
        Assert.Contains("SNAPSHOT_DB", offlineScript);
        Assert.Contains("PORTAL_SESSION_EXPIRED", offlineScript);
        Assert.Contains("يتطلب هذا الإجراء اتصالاً بالإنترنت", offlineScript);
    }

    [Fact]
    public async Task Portal_login_is_persistent_and_opens_the_student_home()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الجلسة");

        var client = AppClient.Create(Factory);
        var token = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });

        Assert.Equal("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
        var html = Decode(await response.Content.ReadAsStringAsync());
        Assert.Contains("نظرة عامة", html);

        // The test client owns the cookie container, so Set-Cookie is not exposed here. Prove the
        // persistent session behaviourally: reopening the portal and the login page both stay on
        // the student home instead of asking for credentials again.
        var reopened = await client.GetAsync("/portal");
        Assert.Equal("/portal", reopened.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("دوراتي", Decode(await reopened.Content.ReadAsStringAsync()));

        var loginPage = await client.GetAsync("/portal/login");
        Assert.Equal("/portal", loginPage.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("نظرة عامة", Decode(await loginPage.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Portal_list_pages_expose_client_side_filter_hooks()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب القوائم",
            invoiceTotal: 800m, invoicePaid: 200m, withCertificate: true);
        await AddNotificationAndPostAsync(phone, "تقنية المعلومات");
        await Factory.WithDbAsync(async db =>
        {
            db.Payments.Add(new Payment
            {
                InvoiceId = seed.InvoiceId!.Value,
                Amount = 200m,
                PaymentMethod = "Cash",
                PaymentDate = DateTime.Now,
                RecordedBy = "اختبار"
            });
            await db.SaveChangesAsync();
            return true;
        });

        var client = await SignInAsync(phone);

        var courses = Decode(await client.GetStringAsync("/portal/courses"));
        Assert.Contains("data-portal-filter-scope=\"courses\"", courses);
        Assert.Contains("data-portal-list=\"courses\"", courses);
        Assert.Contains("data-role=\"search\"", courses);
        Assert.Contains("data-role=\"filter\"", courses);
        Assert.Contains("data-role=\"sort\"", courses);

        var certificates = Decode(await client.GetStringAsync("/portal/certificates"));
        Assert.Contains("data-portal-filter-scope=\"certificates\"", certificates);
        Assert.Contains("data-portal-list=\"certificates\"", certificates);

        var payments = Decode(await client.GetStringAsync("/portal/payments"));
        Assert.Contains("data-portal-filter-scope=\"invoices\"", payments);
        Assert.Contains("data-portal-filter-scope=\"payments\"", payments);
        Assert.Contains("data-portal-list=\"invoices\"", payments);
        Assert.Contains("data-portal-list=\"payments\"", payments);

        // Recommendations require a live batch, so make sure the page has at least one to render.
        await CreateCategoryScenarioAsync();
        var events = Decode(await client.GetStringAsync("/portal/events"));
        Assert.Contains("data-portal-filter-scope=\"news\"", events);
        Assert.Contains("data-portal-list=\"news\"", events);
        Assert.Contains("data-portal-filter-scope=\"events-courses\"", events);
        Assert.Contains("data-portal-list=\"events-courses\"", events);

        var notifications = Decode(await client.GetStringAsync("/portal/notifications"));
        Assert.Contains("data-portal-filter-scope=\"notifications\"", notifications);
        Assert.Contains("data-portal-list=\"notifications\"", notifications);
        Assert.Contains("تعيين كمقروء", notifications);
    }

    [Fact]
    public async Task Profile_keeps_logout_available_and_guards_server_actions()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);

        var client = await SignInAsync(phone);
        var response = await client.GetAsync("/portal/profile/security");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var html = Decode(await response.Content.ReadAsStringAsync());

        Assert.Contains("data-portal-logout", html);
        Assert.Contains("data-requires-network", html);
        Assert.Contains("تسجيل الخروج", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
    }

    [Fact]
    public async Task Email_verification_rejects_a_ticket_for_another_address()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب التحقق");
        var client = await SignInAsync(phone);

        var requestedEmail = NewEmail();
        var request = await client.PostJsonWithCsrfAsync(
            "/api/portal/profile/email/request-otp", new { email = requestedEmail });
        using var requestDoc = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        Assert.True(requestDoc.RootElement.GetProperty("success").GetBoolean());
        var token = requestDoc.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var code = Factory.Messages.LastCodeFor(requestedEmail)!;
        var otherEmail = NewEmail();
        var verify = await client.PostJsonWithCsrfAsync(
            "/api/portal/profile/email/verify", new { token, code, email = otherEmail });
        using var verifyDoc = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.False(verifyDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("لا يخص هذا البريد",
            verifyDoc.RootElement.GetProperty("message").GetString() ?? string.Empty);

        var storedEmail = await Factory.WithDbAsync(db => db.Students
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => s.Email)
            .SingleAsync());
        Assert.NotEqual(otherEmail, storedEmail);
    }

    [Fact]
    public async Task Notifications_are_separate_from_news_and_can_be_marked_read()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الإشعارات",
            courseId: setup.CourseAId);
        var seed = await AddNotificationAndPostAsync(phone, setup.CategoryName);

        var client = await SignInAsync(phone);
        var overview = Decode(await client.GetStringAsync("/portal"));
        Assert.Contains("مركز الإشعارات", overview);
        Assert.Contains("آخر الأخبار", overview);
        Assert.DoesNotContain("الإشعارات والأخبار", overview);

        using var firstDoc = JsonDocument.Parse(await client.GetStringAsync("/api/portal/notifications"));
        var first = firstDoc.RootElement.GetProperty("data");
        Assert.Equal(1, first.GetProperty("unreadCount").GetInt32());
        var target = first.GetProperty("notifications").EnumerateArray()
            .First(n => n.GetProperty("notificationId").GetInt32() == seed.NotificationId);
        Assert.False(target.GetProperty("isRead").GetBoolean());
        var key = target.GetProperty("key").GetString();
        Assert.False(string.IsNullOrWhiteSpace(key));

        var token = await client.FetchTokenAsync("/portal/notifications");
        var marked = await client.PostFormWithTokenAsync(token, "/portal/notifications/read", new[]
        {
            new KeyValuePair<string, string>("key", key!)
        });
        Assert.Equal("/portal/notifications", marked.RequestMessage?.RequestUri?.AbsolutePath);

        using var secondDoc = JsonDocument.Parse(await client.GetStringAsync("/api/portal/notifications"));
        var second = secondDoc.RootElement.GetProperty("data");
        Assert.Equal(0, second.GetProperty("unreadCount").GetInt32());
        var read = second.GetProperty("notifications").EnumerateArray()
            .First(n => n.GetProperty("notificationId").GetInt32() == seed.NotificationId);
        Assert.True(read.GetProperty("isRead").GetBoolean());
    }

    [Fact]
    public async Task Mark_all_notifications_read_clears_the_badge_in_one_request()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب القراءة",
            courseId: setup.CourseAId);
        await AddNotificationAndPostAsync(phone, setup.CategoryName);

        var client = await SignInAsync(phone);
        var token = await client.FetchTokenAsync("/portal/notifications");
        var response = await client.PostFormWithTokenAsync(token, "/portal/notifications/read-all",
            Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal("/portal/notifications", response.RequestMessage?.RequestUri?.AbsolutePath);

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/portal/notifications"));
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(0, data.GetProperty("unreadCount").GetInt32());
        Assert.All(data.GetProperty("notifications").EnumerateArray(),
            n => Assert.True(n.GetProperty("isRead").GetBoolean()));
    }

    [Fact]
    public async Task Events_page_combines_news_and_recommended_courses()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الأحداث",
            courseId: setup.CourseAId);
        await AddNotificationAndPostAsync(phone, setup.CategoryName);

        var client = await SignInAsync(phone);
        var html = Decode(await client.GetStringAsync("/portal/events"));

        Assert.Contains("الأخبار والإعلانات", html);
        Assert.Contains("دورات جديدة ومقترحة", html);
        Assert.Contains($"إعلان هام عن {setup.CategoryName}", html);
        Assert.Contains(setup.CategoryName, html);
        Assert.Contains("لأنك مهتم بفئة", html);
        Assert.Contains($"/Registration/Register?courseId={setup.CourseBId}", html);
        Assert.DoesNotContain($"/Registration/Register?courseId={setup.CourseAId}", html);
        Assert.DoesNotContain("href=\"/\"", html);
    }

    [Fact]
    public async Task Recommendations_explain_why_and_skip_courses_with_live_applications()
    {
        var setup = await CreateCategoryScenarioAsync();
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الاقتراحات",
            courseId: setup.CourseAId);

        // A third course in the same category with a live batch should be suggested, while course B
        // is withheld because the student already has an open application for it.
        var courseCId = await Factory.WithDbAsync(async db =>
        {
            var instructorId = await db.Instructors.Select(i => i.InstructorId).FirstAsync();
            var categoryId = await db.Courses.Where(c => c.CourseId == setup.CourseBId)
                .Select(c => c.CategoryId).FirstAsync();
            var suffix = Guid.NewGuid().ToString("N")[..8];

            var course = new Course
            {
                CourseName = $"الحوسبة السحابية {suffix}",
                CourseNameArabic = $"الحوسبة السحابية {suffix}",
                CourseNameEnglish = $"Cloud Computing {suffix}",
                CategoryId = categoryId,
                InstructorId = instructorId,
                Price = 900m,
                Status = CourseStatuses.OpenForRegistration,
                StartDate = DateTime.Today.AddDays(30),
                CreatedAt = DateTime.Now
            };
            db.Courses.Add(course);
            await db.SaveChangesAsync();

            db.CourseBatches.Add(new CourseBatch
            {
                CourseId = course.CourseId,
                BatchCode = $"C-{suffix}",
                StartDate = course.StartDate,
                Status = BatchStatuses.Published,
                DeliveryMode = DeliveryModes.InPerson,
                Capacity = 20
            });

            var batchB = await db.CourseBatches.FirstAsync(b => b.CourseId == setup.CourseBId);
            db.Applications.Add(new Application
            {
                ApplicationNumber = $"APP-{suffix}",
                StudentId = seed.StudentId,
                CourseId = setup.CourseBId,
                BatchId = batchB.BatchId,
                Stage = ApplicationStages.Submitted,
                SubmittedAt = DateTime.Now,
                CreatedAt = DateTime.Now
            });

            await db.SaveChangesAsync();
            return course.CourseId;
        });

        var client = await SignInAsync(phone);
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/portal/recommendations?take=10"));
        var items = doc.RootElement.GetProperty("data").EnumerateArray().ToList();

        Assert.DoesNotContain(items, c => c.GetProperty("courseId").GetInt32() == setup.CourseAId);
        Assert.DoesNotContain(items, c => c.GetProperty("courseId").GetInt32() == setup.CourseBId);

        var suggestion = items.FirstOrDefault(c => c.GetProperty("courseId").GetInt32() == courseCId);
        Assert.NotEqual(default, suggestion);
        var reason = suggestion.GetProperty("reason").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains(setup.CategoryName, reason!);
    }

    private async Task<AppClient> SignInAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var token = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });
        Assert.Equal("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
        return client;
    }

    private async Task<CategoryScenario> CreateCategoryScenarioAsync()
    {
        return await Factory.WithDbAsync(async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var category = new Category
            {
                CategoryName = $"تقنية المعلومات {suffix}",
                IsActive = true
            };
            db.Categories.Add(category);
            await db.SaveChangesAsync();

            var instructorId = await db.Instructors.Select(i => i.InstructorId).FirstAsync();
            var courseA = new Course
            {
                CourseName = $"أساسيات الشبكات {suffix}",
                CourseNameArabic = $"أساسيات الشبكات {suffix}",
                CourseNameEnglish = $"Networking Basics {suffix}",
                CategoryId = category.CategoryId,
                InstructorId = instructorId,
                Price = 500m,
                Status = CourseStatuses.OpenForRegistration,
                StartDate = DateTime.Today.AddDays(14),
                CreatedAt = DateTime.Now
            };
            var courseB = new Course
            {
                CourseName = $"أمن المعلومات {suffix}",
                CourseNameArabic = $"أمن المعلومات {suffix}",
                CourseNameEnglish = $"Information Security {suffix}",
                CategoryId = category.CategoryId,
                InstructorId = instructorId,
                Price = 700m,
                Status = CourseStatuses.OpenForRegistration,
                StartDate = DateTime.Today.AddDays(21),
                CreatedAt = DateTime.Now
            };
            db.Courses.AddRange(courseA, courseB);
            await db.SaveChangesAsync();

            // Recommendations now require a live batch, so the fixtures must offer one to enrol in.
            db.CourseBatches.AddRange(
                new CourseBatch
                {
                    CourseId = courseA.CourseId,
                    BatchCode = $"A-{suffix}",
                    StartDate = courseA.StartDate,
                    Status = BatchStatuses.Published,
                    DeliveryMode = DeliveryModes.InPerson,
                    Capacity = 20
                },
                new CourseBatch
                {
                    CourseId = courseB.CourseId,
                    BatchCode = $"B-{suffix}",
                    StartDate = courseB.StartDate,
                    Status = BatchStatuses.Published,
                    DeliveryMode = DeliveryModes.InPerson,
                    Capacity = 20
                });
            await db.SaveChangesAsync();

            return new CategoryScenario(category.CategoryName, courseA.CourseId, courseB.CourseId);
        });
    }

    private async Task<NoticeSeed> AddNotificationAndPostAsync(string phone, string categoryName)
    {
        return await Factory.WithDbAsync(async db =>
        {
            var normalized = PhoneNumbers.Normalize(phone)!;
            var notification = new AppNotification
            {
                Recipient = "طالب الاختبار",
                PhoneNumber = normalized,
                NotificationType = "PaymentReminder",
                Message = "يرجى سداد المتبقي من رسوم الدورة.",
                Channel = "SMS",
                Status = "Sent",
                SentAt = DateTime.Now,
                CreatedAt = DateTime.Now
            };
            db.Notifications.Add(notification);

            var post = new Post
            {
                Title = $"إعلان هام عن {categoryName}",
                Content = $"نفتح باب التسجيل في دورات {categoryName} الجديدة.",
                PostType = "News",
                Status = "Published",
                Author = "اختبار",
                PublishedAt = DateTime.Now,
                CreatedAt = DateTime.Now
            };
            var generalPost = new Post
            {
                Title = "خبر عام عن المركز",
                Content = "نرحب بزوارنا الكرام ونتمنى لهم تجربة موفقة.",
                PostType = "News",
                Status = "Published",
                Author = "اختبار",
                PublishedAt = DateTime.Now.AddDays(-2),
                CreatedAt = DateTime.Now.AddDays(-2)
            };
            db.Posts.AddRange(post, generalPost);
            await db.SaveChangesAsync();

            return new NoticeSeed(notification.NotificationId, post.PostId, generalPost.PostId);
        });
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"portal-{Guid.NewGuid():N}@example.com";

    private sealed record CategoryScenario(string CategoryName, int CourseAId, int CourseBId);

    private sealed record NoticeSeed(int NotificationId, int PostId, int GeneralPostId);
}
