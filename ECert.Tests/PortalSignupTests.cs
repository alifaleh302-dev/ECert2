using System.Net;
using System.Text.RegularExpressions;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Self-service account creation. The verified phone decides the path: a number with a password is
/// sent back to sign-in, a number without one completes the existing record, and a new number
/// creates a student that adopts the applications submitted with it.
/// </summary>
[Collection(AppCollection.Name)]
public class PortalSignupTests
{
    private const string Password = "Signup#2026";

    private readonly AppFixture _fixture;

    public PortalSignupTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Signup_send_limit_states_the_remaining_wait()
    {
        var limit = await Factory.WithDbAsync(db => db.OtpPolicy.AsNoTracking()
            .Select(p => p.GuestMaxSendsPerHour).FirstAsync());
        Assert.True(limit > 0, "the test policy must cap guest sends per hour");

        var phone = NewPhone();
        var client = AppClient.Create(Factory);
        HttpResponseMessage? last = null;
        for (var i = 0; i <= limit; i++)
        {
            last = await client.PostFormAsync("/portal/signup", "/portal/signup/send",
                new Dictionary<string, string> { ["Phone"] = phone });
        }

        var body = WebUtility.HtmlDecode(await last!.Content.ReadAsStringAsync());
        Assert.Contains("أعد المحاولة بعد", body);
        Assert.Contains("data-retry-seconds", body);
    }

    [Fact]
    public async Task Signup_page_opens_for_a_staff_member_logged_in_in_the_same_browser()
    {
        var (user, password) = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewStudents);
        var staff = AppClient.Create(Factory);
        await staff.LoginAsync(user, password);

        var page = await staff.GetAsync("/portal/signup");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/portal/signup", page.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("إنشاء حساب جديد", WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Signup_creates_the_account_and_adopts_the_application_with_the_same_phone()
    {
        var phone = NewPhone();
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var applicationId = await SeedApplicationAsync(courseId, phone);

        var client = AppClient.Create(Factory);
        var landing = await RunSignupAsync(client, phone, "طالب جديد", "New Student");

        Assert.Equal("/portal", landing.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("دوراتي", WebUtility.HtmlDecode(await landing.Content.ReadAsStringAsync()));

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.Phone == PhoneNumbers.Normalize(phone)));
        Assert.Equal("طالب جديد", student.FullNameArabic);
        Assert.Equal("New Student", student.FullNameEnglish);
        Assert.NotNull(student.PasswordHash);
        Assert.NotNull(student.PhoneVerifiedAt);
        Assert.NotNull(student.UniversityId);
        Assert.NotNull(student.AcademicLevel);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == applicationId));
        Assert.Equal(student.StudentId, application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Linked, application.IdentityStatus);
        Assert.Equal("self:signup", application.IdentityResolvedBy);

        var login = AppClient.Create(Factory);
        var token = await login.FetchTokenAsync("/portal/login");
        var signedIn = await login.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", Password)
        });
        Assert.Equal("/portal", signedIn.RequestMessage?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task Signup_reports_an_existing_password_right_after_the_code()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var before = await Factory.WithDbAsync(db => db.Students.CountAsync());

        var client = AppClient.Create(Factory);
        var verified = await RunSignupUntilVerifiedAsync(client, phone);

        Assert.Equal("/portal/signup/verify", verified.RequestMessage?.RequestUri?.AbsolutePath);
        var html = WebUtility.HtmlDecode(await verified.Content.ReadAsStringAsync());
        Assert.Contains("هذا الرقم لديه حساب بالفعل", html);
        Assert.Contains("/portal/login", html);

        var after = await Factory.WithDbAsync(db => db.Students.CountAsync());
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Signup_completes_an_account_that_has_no_password_and_keeps_its_enrollment()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, password: null);
        var normalized = PhoneNumbers.Normalize(phone)!;

        var client = AppClient.Create(Factory);
        var landing = await RunSignupAsync(client, phone, "اسم مكتمل", "Completed Name");
        Assert.Equal("/portal", landing.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.Phone == normalized));
        Assert.Equal(seed.StudentId, student.StudentId);
        Assert.NotNull(student.PasswordHash);
        Assert.Equal("اسم مكتمل", student.FullNameArabic);

        var registration = await Factory.WithDbAsync(db => db.Registrations.AsNoTracking()
            .SingleAsync(r => r.RegistrationId == seed.RegistrationId));
        Assert.Equal(seed.StudentId, registration.StudentId);
    }

    [Fact]
    public async Task Reset_password_saves_the_password_without_asking_for_any_profile_field()
    {
        var phone = NewPhone();
        var normalized = PhoneNumbers.Normalize(phone)!;
        var seed = await Factory.SeedPortalStudentAsync(phone, password: null);

        var client = AppClient.Create(Factory);
        var request = await client.PostFormAsync("/portal/forgot-password", "/portal/forgot-password",
            new Dictionary<string, string> { ["Identifier"] = phone });
        Assert.Equal("/portal/verify", request.RequestMessage?.RequestUri?.AbsolutePath);

        var verifyHtml = await request.Content.ReadAsStringAsync();
        var otpToken = HiddenValue(verifyHtml, "Token");
        var code = Factory.Messages.LastCodeFor(normalized)!;
        var verifyFormToken = await client.FetchTokenAsync("/portal/verify");
        var verified = await client.PostFormWithTokenAsync(verifyFormToken, "/portal/verify", new[]
        {
            new KeyValuePair<string, string>("Token", otpToken),
            new KeyValuePair<string, string>("Code", code)
        });
        Assert.Equal("/portal/reset-password", verified.RequestMessage?.RequestUri?.AbsolutePath);

        var page = WebUtility.HtmlDecode(await verified.Content.ReadAsStringAsync());
        Assert.DoesNotContain("ناقص في ملفك", page);
        Assert.DoesNotContain("Details.UniversityId", page);
        Assert.DoesNotContain("Details.FullNameArabic", page);
        var setupToken = HiddenValue(page, "Token");

        var setToken = await client.FetchTokenAsync("/portal/reset-password");
        var saved = await client.PostFormWithTokenAsync(setToken, "/portal/reset-password", new[]
        {
            new KeyValuePair<string, string>("Token", setupToken),
            new KeyValuePair<string, string>("NewPassword", Password),
            new KeyValuePair<string, string>("ConfirmPassword", Password)
        });

        Assert.Equal("/portal", saved.RequestMessage?.RequestUri?.AbsolutePath);
        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.StudentId == seed.StudentId));
        Assert.NotNull(student.PasswordHash);
        Assert.Null(student.UniversityId);
    }
    [Fact]
    public async Task Password_step_ships_client_side_policy_hooks()
    {
        var client = AppClient.Create(Factory);
        var verified = await RunSignupUntilVerifiedAsync(client, NewPhone());
        Assert.Equal("/portal/signup/details", verified.RequestMessage?.RequestUri?.AbsolutePath);

        var chain = await AcademicChainAsync();
        var detailsToken = await client.FetchTokenAsync("/portal/signup/details");
        var details = await client.PostFormWithTokenAsync(detailsToken, "/portal/signup/details", new[]
        {
            new KeyValuePair<string, string>("FullNameArabic", "اسم التحقق"),
            new KeyValuePair<string, string>("FullNameEnglish", "Policy Hooks"),
            new KeyValuePair<string, string>("Gender", "Male"),
            new KeyValuePair<string, string>("UniversityId", chain.UniversityId.ToString()),
            new KeyValuePair<string, string>("CollegeId", chain.CollegeId.ToString()),
            new KeyValuePair<string, string>("AcademicSpecializationId", chain.SpecializationId.ToString()),
            new KeyValuePair<string, string>("AcademicLevel", chain.Level)
        });
        Assert.Equal("/portal/signup/password", details.RequestMessage?.RequestUri?.AbsolutePath);

        var html = await details.Content.ReadAsStringAsync();
        Assert.Contains("data-password-form", html);
        Assert.Contains("data-password-new", html);
        Assert.Contains("data-password-confirm", html);
        Assert.Contains("data-password-strength", html);
        Assert.Contains("/js/password-policy.js", html);
    }

    [Fact]
    public async Task The_portal_otp_route_is_gone()
    {
        var client = AppClient.Create(Factory);

        var response = await client.GetAsync("/portal/otp");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<HttpResponseMessage> RunSignupAsync(
        AppClient client, string phone, string arabicName, string englishName)
    {
        var verified = await RunSignupUntilVerifiedAsync(client, phone);
        Assert.Equal("/portal/signup/details", verified.RequestMessage?.RequestUri?.AbsolutePath);

        var chain = await AcademicChainAsync();
        var detailsToken = await client.FetchTokenAsync("/portal/signup/details");
        var details = await client.PostFormWithTokenAsync(detailsToken, "/portal/signup/details", new[]
        {
            new KeyValuePair<string, string>("FullNameArabic", arabicName),
            new KeyValuePair<string, string>("FullNameEnglish", englishName),
            new KeyValuePair<string, string>("Gender", "Male"),
            new KeyValuePair<string, string>("UniversityId", chain.UniversityId.ToString()),
            new KeyValuePair<string, string>("CollegeId", chain.CollegeId.ToString()),
            new KeyValuePair<string, string>("AcademicSpecializationId", chain.SpecializationId.ToString()),
            new KeyValuePair<string, string>("AcademicLevel", chain.Level)
        });
        Assert.Equal("/portal/signup/password", details.RequestMessage?.RequestUri?.AbsolutePath);

        var passwordToken = await client.FetchTokenAsync("/portal/signup/password");
        return await client.PostFormWithTokenAsync(passwordToken, "/portal/signup/password", new[]
        {
            new KeyValuePair<string, string>("NewPassword", Password),
            new KeyValuePair<string, string>("ConfirmPassword", Password)
        });
    }

    private async Task<HttpResponseMessage> RunSignupUntilVerifiedAsync(AppClient client, string phone)
    {
        var sendToken = await client.FetchTokenAsync("/portal/signup");
        var send = await client.PostFormWithTokenAsync(sendToken, "/portal/signup/send", new[]
        {
            new KeyValuePair<string, string>("Phone", phone)
        });
        Assert.Equal("/portal/signup/verify", send.RequestMessage?.RequestUri?.AbsolutePath);

        var otpToken = HiddenValue(await send.Content.ReadAsStringAsync(), "Token");
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!);
        Assert.NotNull(code);

        var verifyToken = await client.FetchTokenAsync("/portal/signup/verify");
        return await client.PostFormWithTokenAsync(verifyToken, "/portal/signup/verify", new[]
        {
            new KeyValuePair<string, string>("Token", otpToken),
            new KeyValuePair<string, string>("Code", code!)
        });
    }

    private Task<(int UniversityId, int CollegeId, int SpecializationId, string Level)> AcademicChainAsync() =>
        Factory.EnsureAcademicCatalogAsync();

    private Task<int> SeedApplicationAsync(int courseId, string phone) =>
        Factory.WithDbAsync(async db =>
        {
            var batchId = await db.CourseBatches.AsNoTracking()
                .Where(b => b.CourseId == courseId)
                .Select(b => b.BatchId)
                .FirstAsync();

            var application = new Application
            {
                ApplicationNumber = $"APP-TEST-{Guid.NewGuid():N}"[..20],
                CourseId = courseId,
                BatchId = batchId,
                Stage = ApplicationStages.UnderReview,
                SubmittedFullNameArabic = "متقدم سابق",
                SubmittedPhone = PhoneNumbers.Normalize(phone),
                IdentityStatus = ApplicationIdentityStatuses.Unresolved
            };
            db.Applications.Add(application);
            await db.SaveChangesAsync();
            return application.ApplicationId;
        });

    private static string HiddenValue(string html, string name)
    {
        var decoded = WebUtility.HtmlDecode(html);
        var match = Regex.Match(decoded, $"name=\"{Regex.Escape(name)}\"\\s+value=\"([^\"]*)\"");
        if (!match.Success)
            throw new InvalidOperationException($"hidden input '{name}' not found");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string NewPhone() => "77" + Random.Shared.Next(1000000, 9999999).ToString("D7");
}
