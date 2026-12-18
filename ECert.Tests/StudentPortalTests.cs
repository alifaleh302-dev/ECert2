using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end tests for the student portal. They drive the real host and MySQL schema: a code is
/// issued through the service, captured instead of being sent, then exchanged for the portal cookie.
/// Nothing in the sign-in path is stubbed except the external message providers.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPortalTests
{
    private readonly AppFixture _fixture;

    public StudentPortalTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Login_page_renders_the_student_experience()
    {
        var client = AppClient.Create(Factory);

        var html = await client.GetStringAsync("/portal/login");

        Assert.Contains("بوابة الطالب", html);
        Assert.Contains("/portal/otp", html);
        Assert.Contains("نسيت كلمة المرور", html);
        Assert.Contains("/portal/forgot-password", html);
        Assert.Contains("name=\"Identifier\"", html);
        // Password login is the primary action; the code flow is only a link.
        Assert.DoesNotContain("إرسال رمز التحقق", html);
        // The portal does not expose the staff shell.
        Assert.DoesNotContain("admin-sidebar", html);
    }

    [Fact]
    public async Task Otp_page_is_presented_as_account_activation()
    {
        var client = AppClient.Create(Factory);

        var html = await client.GetStringAsync("/portal/otp");

        Assert.Contains("تفعيل الحساب", html);
        Assert.Contains("تعيين كلمة المرور", html);
        Assert.Contains("نفس رقم الواتساب الذي كتبته في طلب التسجيل", html);
        Assert.Contains("name=\"Identifier\"", html);
    }

    [Fact]
    public async Task Resending_a_decoy_ticket_answers_like_a_live_challenge()
    {
        using var scope = Factory.Services.CreateScope();
        var otp = scope.ServiceProvider.GetRequiredService<StudentOtpService>();
        var login = scope.ServiceProvider.GetRequiredService<StudentLoginService>();

        var decoy = otp.IssueDecoy(StudentOtpChallenge.WhatsAppChannel, "+9677***99");
        var resend = await login.ResendAsync(decoy.Token, "127.0.0.1");

        Assert.True(resend.Ok);
        Assert.False(string.IsNullOrWhiteSpace(resend.Token));
        Assert.Equal("+9677***99", resend.MaskedDestination);
        Assert.Null(resend.Error);
    }

    [Fact]
    public async Task Portal_redirects_anonymous_visitors_to_its_own_login()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/portal");

        Assert.Equal("/portal/login", response.RequestMessage?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task Mvc_login_flow_delivers_code_and_opens_dashboard()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب البوابة");
        var client = AppClient.Create(Factory);

        var formToken = await client.FetchTokenAsync("/portal/login");
        var send = await client.PostFormWithTokenAsync(formToken, "/portal/login",
            new Dictionary<string, string> { ["Identifier"] = phone });

        Assert.Equal("/portal/verify", send.RequestMessage?.RequestUri?.AbsolutePath);
        var verifyHtml = await send.Content.ReadAsStringAsync();
        Assert.Contains("رمز التحقق", verifyHtml);

        var hiddenToken = Regex.Match(verifyHtml, "name=\"Token\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.False(string.IsNullOrWhiteSpace(hiddenToken));

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var verifyToken = await client.FetchTokenAsync("/portal/verify");
        var verify = await client.PostFormWithTokenAsync(verifyToken, "/portal/verify",
            new Dictionary<string, string>
            {
                ["Token"] = hiddenToken,
                ["Code"] = code,
                ["MaskedDestination"] = "",
                ["ChannelLabel"] = ""
            });

        Assert.Equal("/portal", verify.RequestMessage?.RequestUri?.AbsolutePath);
        var dashboard = Decode(await verify.Content.ReadAsStringAsync());
        Assert.Contains("طالب البوابة", dashboard);
        Assert.Contains("دوراتي", dashboard);
    }

    [Fact]
    public async Task Api_sign_in_with_phone_scopes_data_to_the_student()
    {
        var courseIds = await Factory.WithDbAsync(db =>
            db.Courses.OrderBy(c => c.CourseId).Take(2).Select(c => c.CourseId).ToListAsync());
        Assert.True(courseIds.Count >= 2, "the seeder must provide at least two courses");

        var courseA = await Factory.FindCourseAsync(courseIds[0]);
        var courseB = await Factory.FindCourseAsync(courseIds[1]);

        var phoneA = NewPhone();
        var seedA = await Factory.SeedPortalStudentAsync(phoneA, fullName: "الطالب الأول",
            courseId: courseIds[0], invoiceTotal: 500m, invoicePaid: 200m, withCertificate: true);
        var seedB = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "الطالب الثاني",
            courseId: courseIds[1]);

        var client = await SignInByPhoneAsync(phoneA);

        var dashboardResponse = await client.GetAsync("/portal");
        var dashboard = Decode(await dashboardResponse.Content.ReadAsStringAsync());
        Assert.Equal("/portal", dashboardResponse.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("الطالب الأول", dashboard);
        Assert.DoesNotContain("الطالب الثاني", dashboard);

        var courses = Decode(await client.GetStringAsync("/portal/courses"));
        Assert.Contains(courseA!.CourseNameArabic!, courses);
        Assert.DoesNotContain(courseB!.CourseNameArabic!, courses);

        var otherCourse = await client.GetAsync($"/portal/courses/{seedB.RegistrationId}");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, otherCourse.StatusCode);

        var ownCourse = await client.GetAsync($"/portal/courses/{seedA.RegistrationId}");
        Assert.Equal(System.Net.HttpStatusCode.OK, ownCourse.StatusCode);

        var me = await client.GetStringAsync("/api/portal/me");
        using var doc = JsonDocument.Parse(me);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(seedA.StudentId, doc.RootElement.GetProperty("data").GetProperty("studentId").GetInt32());
    }

    [Fact]
    public async Task Api_sign_in_with_email_uses_the_email_channel()
    {
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), email: email, fullName: "طالبة البريد");

        var client = AppClient.Create(Factory);
        var (ok, token) = await RequestCodeAsync(client, email);
        Assert.True(ok);

        Assert.Equal("Email", Factory.Messages.Sent.Last(m => m.Destination == email).Channel);
        var code = Factory.Messages.LastCodeFor(email)!;
        var verified = await VerifyCodeAsync(client, token, code);
        Assert.True(verified);

        var me = await client.GetStringAsync("/api/portal/me");
        using var doc = JsonDocument.Parse(me);
        Assert.Equal(email, doc.RootElement.GetProperty("data").GetProperty("email").GetString());
        Assert.Equal(seed.StudentId, doc.RootElement.GetProperty("data").GetProperty("studentId").GetInt32());
    }

    [Fact]
    public async Task Portal_pages_render_for_a_signed_in_student()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الصفحات",
            invoiceTotal: 400m, invoicePaid: 400m, withCertificate: true);
        var client = await SignInByPhoneAsync(phone);

        foreach (var path in new[] { "/portal", "/portal/courses", "/portal/certificates", "/portal/payments", "/portal/profile" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        }

        var certificates = Decode(await client.GetStringAsync("/portal/certificates"));
        var certificateNumber = await Factory.WithDbAsync(db =>
            db.Certificates.Where(c => c.CertificateId == seed.CertificateId).Select(c => c.CertificateNumber).SingleAsync());
        Assert.Contains(certificateNumber, certificates);
    }

    [Fact]
    public async Task Api_dashboard_returns_the_student_summary()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, invoiceTotal: 300m, invoicePaid: 100m);
        var client = await SignInByPhoneAsync(phone);

        var json = await client.GetStringAsync("/api/portal/dashboard");
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        var stats = doc.RootElement.GetProperty("data").GetProperty("stats");
        Assert.Equal(1, stats.GetProperty("activeCourses").GetInt32());
        Assert.Equal(200m, stats.GetProperty("outstanding").GetDecimal());
    }

    [Fact]
    public async Task Unknown_identifier_gets_a_decoy_ticket_and_no_message()
    {
        var phone = NewPhone();
        var client = AppClient.Create(Factory);

        var (ok, token) = await RequestCodeAsync(client, phone);

        Assert.True(ok);
        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.Equal(0, Factory.Messages.CountFor(PhoneNumbers.Normalize(phone)!));

        var verified = await VerifyCodeAsync(client, token, "123456");
        Assert.False(verified);
    }

    [Fact]
    public async Task Codes_are_stored_hashed_and_consumed_after_use()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var (ok, token) = await RequestCodeAsync(client, phone);
        Assert.True(ok);
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;

        var challenge = await Factory.WithDbAsync(db =>
            db.StudentOtpChallenges.Where(c => c.StudentId == seed.StudentId)
                .OrderByDescending(c => c.StudentOtpChallengeId).FirstAsync());
        Assert.NotEqual(code, challenge.CodeHash);
        Assert.Equal(64, challenge.CodeHash.Length);
        Assert.Null(challenge.ConsumedAt);

        Assert.True(await VerifyCodeAsync(client, token, code));

        var consumed = await Factory.WithDbAsync(db =>
            db.StudentOtpChallenges.Where(c => c.StudentOtpChallengeId == challenge.StudentOtpChallengeId)
                .Select(c => c.ConsumedAt).SingleAsync());
        Assert.NotNull(consumed);

        // The same ticket cannot be replayed.
        Assert.False(await VerifyCodeAsync(client, token, code));
    }

    [Fact]
    public async Task Wrong_codes_are_limited_to_five_attempts()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var (ok, token) = await RequestCodeAsync(client, phone);
        Assert.True(ok);
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var wrong = code == "000000" ? "000001" : "000000";

        for (var attempt = 0; attempt < 5; attempt++)
            Assert.False(await VerifyCodeAsync(client, token, wrong));

        // The fifth failure burns the challenge even though the code was right.
        Assert.False(await VerifyCodeAsync(client, token, code));

        var stored = await Factory.WithDbAsync(db =>
            db.StudentOtpChallenges.Where(c => c.StudentId == seed.StudentId)
                .OrderByDescending(c => c.StudentOtpChallengeId).FirstAsync());
        Assert.Equal(5, stored.Attempts);
        Assert.NotNull(stored.ConsumedAt);
    }

    [Fact]
    public async Task Code_requests_are_capped_per_student()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        for (var i = 0; i < 5; i++)
        {
            var (ok, _) = await RequestCodeAsync(client, phone);
            Assert.True(ok);
        }

        var (sixthOk, sixthToken) = await RequestCodeAsync(client, phone);
        Assert.False(sixthOk);
        Assert.True(string.IsNullOrEmpty(sixthToken));
    }

    [Fact]
    public async Task Updating_the_email_changes_how_the_student_signs_in()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInByPhoneAsync(phone);
        var clientStudentId = seed.StudentId;

        var newEmail = NewEmail();

        // The JSON endpoint must reject a cross-site post without the antiforgery header.
        var withoutCsrf = await client.PostJsonAsync("/api/portal/profile/email/request-otp", new { email = newEmail });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, withoutCsrf.StatusCode);

        var request = await client.PostJsonWithCsrfAsync("/api/portal/profile/email/request-otp", new { email = newEmail });
        using var requestDoc = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        Assert.True(requestDoc.RootElement.GetProperty("success").GetBoolean());
        var otpToken = requestDoc.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(otpToken));

        var code = Factory.Messages.LastCodeFor(newEmail)!;
        var verify = await client.PostJsonWithCsrfAsync("/api/portal/profile/email/verify",
            new { token = otpToken, code, email = newEmail });
        using (var verifyDoc = JsonDocument.Parse(await verify.Content.ReadAsStringAsync()))
            Assert.True(verifyDoc.RootElement.GetProperty("success").GetBoolean());

        var stored = await Factory.WithDbAsync(db =>
            db.Students.Where(s => s.StudentId == clientStudentId).Select(s => new { s.Email, s.EmailVerifiedAt }).SingleAsync());
        Assert.Equal(newEmail, stored.Email);
        Assert.NotNull(stored.EmailVerifiedAt);

        var actions = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Student" && a.EntityId == clientStudentId)
            .Select(a => a.Action).ToListAsync());
        Assert.Contains("RequestEmailChange", actions);
        Assert.Contains("ConfirmEmailChange", actions);

        var secondClient = AppClient.Create(Factory);
        var (ok, token) = await RequestCodeAsync(secondClient, newEmail);
        Assert.True(ok);
        Assert.True(await VerifyCodeAsync(secondClient, token, Factory.Messages.LastCodeFor(newEmail)!));
    }

    [Fact]
    public async Task Staff_session_does_not_open_the_student_portal()
    {
        var admin = AppClient.Create(Factory);
        await admin.LoginAsync("admin", TestAppFactory.AdminPassword);

        var response = await admin.GetAsync("/portal");

        Assert.Equal("/portal/login", response.RequestMessage?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task Portal_api_is_closed_without_a_student_session()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/api/portal/me");

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Profile_email_change_is_saved_only_after_the_code_is_verified()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInByPhoneAsync(phone);
        var newEmail = NewEmail();

        var pageToken = await client.FetchTokenAsync("/portal/profile");
        var request = await client.PostFormWithTokenAsync(pageToken, "/portal/profile/email/request-otp",
            new[] { new KeyValuePair<string, string>("Email", newEmail) });
        Assert.Equal("/portal/profile/contact", request.RequestMessage?.RequestUri?.AbsolutePath);

        var pendingToken = HiddenToken(await request.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(pendingToken));

        var before = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => new { s.Email, s.EmailVerifiedAt }).SingleAsync());
        Assert.Null(before.Email);
        Assert.Null(before.EmailVerifiedAt);

        var code = Factory.Messages.LastCodeFor(newEmail)!;
        var formToken = await client.FetchTokenAsync("/portal/profile");
        var verify = await client.PostFormWithTokenAsync(formToken, "/portal/profile/email/verify", new[]
        {
            new KeyValuePair<string, string>("Token", pendingToken),
            new KeyValuePair<string, string>("Code", code)
        });
        Assert.Equal("/portal/profile/contact", verify.RequestMessage?.RequestUri?.AbsolutePath);

        var after = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => new { s.Email, s.EmailVerifiedAt }).SingleAsync());
        Assert.Equal(newEmail, after.Email);
        Assert.NotNull(after.EmailVerifiedAt);
    }

    [Fact]
    public async Task Unverified_email_cannot_request_a_login_code()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var email = NewEmail();
        await Factory.WithDbAsync(async db =>
        {
            var student = await db.Students.SingleAsync(s => s.StudentId == seed.StudentId);
            student.Email = email;
            student.EmailVerifiedAt = null;
            await db.SaveChangesAsync();
            return true;
        });

        var client = AppClient.Create(Factory);
        var (ok, token) = await RequestCodeAsync(client, email);

        Assert.True(ok);
        Assert.Equal(0, Factory.Messages.CountFor(email));
        Assert.False(await VerifyCodeAsync(client, token, "123456"));
    }

    [Fact]
    public async Task Profile_updates_academic_details_from_the_active_catalog()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var (universityId, collegeId, specializationId, level) = await EnsureAcademicCatalogAsync();
        var client = await SignInByPhoneAsync(phone);

        var pageToken = await client.FetchTokenAsync("/portal/profile");
        var response = await client.PostFormWithTokenAsync(pageToken, "/portal/profile", new[]
        {
            new KeyValuePair<string, string>("FullNameArabic", "طالب البوابة"),
            new KeyValuePair<string, string>("FullNameEnglish", "Portal Student"),
            new KeyValuePair<string, string>("Gender", "Male"),
            new KeyValuePair<string, string>("UniversityId", universityId.ToString()),
            new KeyValuePair<string, string>("CollegeId", collegeId.ToString()),
            new KeyValuePair<string, string>("AcademicSpecializationId", specializationId.ToString()),
            new KeyValuePair<string, string>("AcademicLevel", level)
        });

        Assert.Equal("/portal/profile", response.RequestMessage?.RequestUri?.AbsolutePath);
        var pending = await Factory.WithDbAsync(db => db.StudentProfileChangeRequests.AsNoTracking()
            .Where(r => r.StudentId == seed.StudentId &&
                        r.Kind == StudentProfileChangeRequestKinds.Profile &&
                        r.Status == StudentProfileChangeRequestStatuses.Pending)
            .Select(r => new
            {
                r.RequestedUniversityId,
                r.RequestedCollegeId,
                r.RequestedAcademicSpecializationId,
                r.RequestedAcademicLevel
            })
            .SingleAsync());
        Assert.Equal(universityId, pending.RequestedUniversityId);
        Assert.Equal(collegeId, pending.RequestedCollegeId);
        Assert.Equal(specializationId, pending.RequestedAcademicSpecializationId);
        Assert.Equal(level, pending.RequestedAcademicLevel);

        var stored = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => new { s.UniversityId, s.CollegeId, s.AcademicSpecializationId, s.AcademicLevel })
            .SingleAsync());
        Assert.Null(stored.UniversityId);
        Assert.Null(stored.CollegeId);
        Assert.Null(stored.AcademicSpecializationId);
        Assert.Null(stored.AcademicLevel);
    }

    [Fact]
    public async Task Email_change_rejects_an_address_owned_by_another_active_student()
    {
        var existingEmail = NewEmail();
        await Factory.SeedPortalStudentAsync(NewPhone(), email: existingEmail);
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInByPhoneAsync(phone);

        var pageToken = await client.FetchTokenAsync("/portal/profile");
        var response = await client.PostFormWithTokenAsync(pageToken, "/portal/profile/email/request-otp",
            new[] { new KeyValuePair<string, string>("Email", existingEmail.ToUpperInvariant()) });

        Assert.Contains("مستخدم لحساب طالب آخر", Decode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(0, Factory.Messages.CountFor(existingEmail));
    }

    [Fact]
    public async Task Profile_phone_change_requires_the_code_sent_to_the_current_number()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInByPhoneAsync(phone);
        var newPhone = NewPhone();

        var pageToken = await client.FetchTokenAsync("/portal/profile");
        var request = await client.PostFormWithTokenAsync(pageToken, "/portal/profile/phone/request-otp",
            new[] { new KeyValuePair<string, string>("NewPhone", newPhone) });
        Assert.Equal("/portal/profile/contact", request.RequestMessage?.RequestUri?.AbsolutePath);

        var pendingToken = HiddenToken(await request.Content.ReadAsStringAsync());
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        Assert.False(string.IsNullOrWhiteSpace(code));

        var unchanged = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId).Select(s => s.Phone).SingleAsync());
        Assert.Equal(PhoneNumbers.Normalize(phone), unchanged);

        var formToken = await client.FetchTokenAsync("/portal/profile");
        var verify = await client.PostFormWithTokenAsync(formToken, "/portal/profile/phone/verify", new[]
        {
            new KeyValuePair<string, string>("Token", pendingToken),
            new KeyValuePair<string, string>("Code", code)
        });
        Assert.Equal("/portal/profile/contact", verify.RequestMessage?.RequestUri?.AbsolutePath);

        var updated = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId).Select(s => s.Phone).SingleAsync());
        Assert.Equal(PhoneNumbers.Normalize(newPhone), updated);
    }

    [Fact]
    public async Task Name_change_after_a_certificate_waits_for_admin_approval()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "الاسم الرسمي", withCertificate: true);
        var client = await SignInByPhoneAsync(phone);

        var pageToken = await client.FetchTokenAsync("/portal/profile");
        var update = await client.PostFormWithTokenAsync(pageToken, "/portal/profile", new[]
        {
            new KeyValuePair<string, string>("FullNameArabic", "اسم جديد"),
            new KeyValuePair<string, string>("FullNameEnglish", "New Official Name"),
            new KeyValuePair<string, string>("Gender", "Male")
        });
        Assert.Equal("/portal/profile", update.RequestMessage?.RequestUri?.AbsolutePath);

        var pending = await Factory.WithDbAsync(db => db.StudentProfileChangeRequests.AsNoTracking()
            .SingleAsync(r => r.StudentId == seed.StudentId &&
                             r.Kind == StudentProfileChangeRequestKinds.Profile &&
                             r.Status == StudentProfileChangeRequestStatuses.Pending));
        var unchanged = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId).Select(s => s.FullNameArabic).SingleAsync());
        Assert.Equal("الاسم الرسمي", unchanged);

        var admin = AppClient.Create(Factory);
        await admin.LoginAsync("admin", TestAppFactory.AdminPassword);
        var adminToken = await admin.FetchTokenAsync($"/Students/Details/{seed.StudentId}");
        var approve = await admin.PostFormWithTokenAsync(adminToken,
            $"/Students/ApproveProfileChange?id={pending.StudentProfileChangeRequestId}",
            new[] { new KeyValuePair<string, string>("note", "تم التحقق") });
        Assert.Equal($"/Students/Details/{seed.StudentId}", approve.RequestMessage?.RequestUri?.AbsolutePath);

        var approved = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId).Select(s => s.FullNameArabic).SingleAsync());
        Assert.Equal("اسم جديد", approved);
    }

    private async Task<(int UniversityId, int CollegeId, int SpecializationId, string Level)> EnsureAcademicCatalogAsync()
    {
        return await Factory.WithDbAsync(async db =>
        {
            var university = await db.Universities.FirstOrDefaultAsync(u => u.IsActive);
            if (university is null)
            {
                university = new University { UniversityName = $"جامعة اختبار {Guid.NewGuid():N}" };
                db.Universities.Add(university);
                await db.SaveChangesAsync();
            }

            var college = await db.Colleges.FirstOrDefaultAsync(c => c.UniversityId == university.UniversityId && c.IsActive);
            if (college is null)
            {
                college = new College { UniversityId = university.UniversityId, CollegeName = $"كلية اختبار {Guid.NewGuid():N}" };
                db.Colleges.Add(college);
                await db.SaveChangesAsync();
            }

            var specialization = await db.AcademicSpecializations.FirstOrDefaultAsync(s =>
                s.CollegeId == college.CollegeId && s.IsActive);
            if (specialization is null)
            {
                specialization = new AcademicSpecialization
                {
                    CollegeId = college.CollegeId,
                    SpecializationName = $"تخصص اختبار {Guid.NewGuid():N}"
                };
                db.AcademicSpecializations.Add(specialization);
                await db.SaveChangesAsync();
            }

            var level = await db.AcademicLevelOptions.FirstOrDefaultAsync(l =>
                l.AcademicSpecializationId == specialization.AcademicSpecializationId && l.IsActive);
            if (level is null)
            {
                level = new AcademicLevelOption
                {
                    AcademicSpecializationId = specialization.AcademicSpecializationId,
                    LevelName = "المستوى الأول"
                };
                db.AcademicLevelOptions.Add(level);
                await db.SaveChangesAsync();
            }

            return (university.UniversityId, college.CollegeId,
                specialization.AcademicSpecializationId, level.LevelName);
        });
    }

    private static string HiddenToken(string html)
    {
        var match = Regex.Match(html, "name=\"Token\"[^>]*value=\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private async Task<AppClient> SignInByPhoneAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var (ok, token) = await RequestCodeAsync(client, phone);
        Assert.True(ok, "requesting a code for a known student should succeed");

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        Assert.True(await VerifyCodeAsync(client, token, code));
        return client;
    }

    private static async Task<(bool Ok, string Token)> RequestCodeAsync(AppClient client, string identifier)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var ok = root.GetProperty("success").GetBoolean();
        var token = ok ? root.GetProperty("data").GetProperty("token").GetString() ?? "" : "";
        return (ok, token);
    }

    private static async Task<bool> VerifyCodeAsync(AppClient client, string token, string code)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("success").GetBoolean();
    }

    private static string Decode(string html) => System.Net.WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"portal.{Guid.NewGuid():N}@example.com";
}
