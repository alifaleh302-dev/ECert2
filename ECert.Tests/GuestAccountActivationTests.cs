using System.Net;
using System.Text.RegularExpressions;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Self-service account activation: a guest proves the phone on his application with a WhatsApp
/// code, the student row is created without staff, and a phone owned by someone else is never linked.
/// </summary>
[Collection(AppCollection.Name)]
public class GuestAccountActivationTests
{
    private readonly AppFixture _fixture;

    public GuestAccountActivationTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Applicant_activates_account_with_whatsapp_code_and_student_is_created()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var normalized = PhoneNumbers.Normalize(app.Phone)!;

        var page = WebUtility.HtmlDecode(await app.Client.GetStringAsync(app.ActivatePath));
        Assert.Contains("تفعيل حسابك في بوابة الطالب", page);

        var send = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
            new Dictionary<string, string> { ["token"] = app.Token });
        send.EnsureSuccessStatusCode();
        var sendHtml = WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync());
        var otpToken = GuestRegistrationFlow.HiddenValue(sendHtml, "otpToken");
        var code = Factory.Messages.LastCodeFor(normalized);
        Assert.NotNull(code);

        var verify = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/verify",
            new Dictionary<string, string>
            {
                ["token"] = app.Token,
                ["otpToken"] = otpToken,
                ["code"] = code!
            });
        verify.EnsureSuccessStatusCode();
        Assert.Equal("/portal/set-password", verify.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.Phone == normalized));
        Assert.NotNull(student.PhoneVerifiedAt);
        Assert.Null(student.PasswordHash);
        Assert.Equal(StudentStatuses.Active, student.Status);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(student.StudentId, application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Created, application.IdentityStatus);
        Assert.Equal("self:phone-otp", application.IdentityResolvedBy);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("IdentityActivate", audit);

        var after = WebUtility.HtmlDecode(await app.Client.GetStringAsync(app.ActivatePath));
        Assert.Contains("غير صالح", after);
    }

    [Fact]
    public async Task Activation_never_links_a_phone_owned_by_another_student()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var localPhone = NewLocalPhone();
        var normalized = PhoneNumbers.Normalize(localPhone)!;

        await Factory.WithDbAsync(async db =>
        {
            db.Students.Add(new Student
            {
                StudentNumber = "T-" + Guid.NewGuid().ToString("N")[..8],
                FullName = "طالب قائم",
                FullNameArabic = "طالب قائم",
                Phone = normalized,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var app = await SubmitGuestAsync(courseId, localPhone);

        var send = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
            new Dictionary<string, string> { ["token"] = app.Token });
        send.EnsureSuccessStatusCode();
        var sendHtml = WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync());
        var otpToken = GuestRegistrationFlow.HiddenValue(sendHtml, "otpToken");
        var code = Factory.Messages.LastCodeFor(normalized);
        Assert.NotNull(code);

        var verify = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/verify",
            new Dictionary<string, string>
            {
                ["token"] = app.Token,
                ["otpToken"] = otpToken,
                ["code"] = code!
            });
        verify.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await verify.Content.ReadAsStringAsync());
        Assert.Contains("مرتبط بحساب طالب قائم", html);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);

        var studentsWithPhone = await Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == normalized));
        Assert.Equal(1, studentsWithPhone);
    }

    [Fact]
    public async Task Activation_codes_are_capped_at_three_per_phone_per_hour()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var send = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
                new Dictionary<string, string> { ["token"] = app.Token });
            send.EnsureSuccessStatusCode();
            var html = WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync());
            Assert.NotNull(GuestRegistrationFlow.HiddenValue(html, "otpToken"));
        }

        var blocked = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
            new Dictionary<string, string> { ["token"] = app.Token });
        blocked.EnsureSuccessStatusCode();
        var blockedHtml = WebUtility.HtmlDecode(await blocked.Content.ReadAsStringAsync());
        Assert.Contains("أُرسل عدد كبير من الرموز", blockedHtml);
    }

    [Fact]
    public async Task Activation_hourly_cap_follows_the_saved_policy()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);

        UseGuestLimits(perHour: 1);
        try
        {
            var first = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
                new Dictionary<string, string> { ["token"] = app.Token });
            first.EnsureSuccessStatusCode();
            var firstHtml = WebUtility.HtmlDecode(await first.Content.ReadAsStringAsync());
            Assert.NotNull(GuestRegistrationFlow.HiddenValue(firstHtml, "otpToken"));

            var second = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
                new Dictionary<string, string> { ["token"] = app.Token });
            second.EnsureSuccessStatusCode();
            var secondHtml = WebUtility.HtmlDecode(await second.Content.ReadAsStringAsync());
            Assert.Contains("أُرسل عدد كبير من الرموز", secondHtml);
        }
        finally
        {
            ResetGuestLimits();
        }
    }

    [Fact]
    public async Task Guest_sending_switch_stops_activation_codes()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);

        UseGuestLimits(perHour: 3, enabled: false);
        try
        {
            var send = await app.Client.PostFormAsync(app.ActivatePath, "/portal/activate/send",
                new Dictionary<string, string> { ["token"] = app.Token });
            send.EnsureSuccessStatusCode();
            var html = WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync());
            Assert.Contains("إرسال رموز التحقق متوقف مؤقتًا", html);
        }
        finally
        {
            ResetGuestLimits();
        }
    }

    private static void UseGuestLimits(int perHour, bool enabled = true) =>
        OtpPolicySnapshot.Update(6, 5, 5, 5, 15, 60, 5, 15, perHour, 0, enabled);

    private static void ResetGuestLimits() =>
        OtpPolicySnapshot.Update(6, 5, 5, 5, 15, 60, 5, 15, 3, 0, true);

    private sealed record GuestApp(int ApplicationId, string Phone, string Token, string ActivatePath, AppClient Client);

    private async Task<GuestApp> SubmitGuestAsync(int courseId, string? phone = null)
    {
        var localPhone = phone ?? NewLocalPhone();
        var normalized = PhoneNumbers.Normalize(localPhone)!;
        var client = AppClient.Create(Factory);

        var fields = new Dictionary<string, string>
        {
            ["CourseId"] = courseId.ToString(),
            ["FullNameArabic"] = "متقدم تفعيل " + Guid.NewGuid().ToString("N")[..6],
            ["FullNameEnglish"] = "Activation Applicant",
            ["Gender"] = "Male",
            ["Phone"] = localPhone
        };

        var (draftToken, _) = await GuestRegistrationFlow.StartWithHtmlAsync(client, courseId, fields);
        var response = await GuestRegistrationFlow.SubmitAsync(client, courseId, draftToken);
        response.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        var match = Regex.Match(html, "href=\"([^\"]*/portal/activate\\?token=[^\"]*)\"");
        Assert.True(match.Success, "activation link not found on the success page");
        var url = new Uri(new Uri("http://localhost"), WebUtility.HtmlDecode(match.Groups[1].Value));
        var query = url.Query;
        var token = Uri.UnescapeDataString(query[(query.IndexOf("token=", StringComparison.Ordinal) + 6)..]);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Where(a => a.SubmittedPhone == normalized && a.CourseId == courseId)
            .OrderByDescending(a => a.ApplicationId)
            .FirstAsync());

        return new GuestApp(application.ApplicationId, localPhone, token, url.PathAndQuery, client);
    }

    private static string NewLocalPhone() =>
        "77" + Random.Shared.Next(1000000, 9999999).ToString("D7");
}
