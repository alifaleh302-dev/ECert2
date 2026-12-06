using System.Net;
using ECert.Models;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end tests for the public course registration form. They pin the fields the form must
/// (and must not) collect, and prove the submitted request is persisted with the country fixed
/// to Yemen even though the visitor never chooses one.
/// </summary>
[Collection(AppCollection.Name)]
public class PublicRegistrationFormTests
{
    private readonly AppFixture _fixture;

    public PublicRegistrationFormTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Form_collects_optional_email_and_fixes_country()
    {
        var courseId = await _fixture.Factory.FirstOpenCourseIdAsync();
        var client = AppClient.Create(_fixture.Factory);

        var html = await client.GetStringAsync($"/Registration/Register?courseId={courseId}");

        // Email is optional and doubles as a portal sign-in; heard-from and country stay removed.
        Assert.Contains("name=\"Email\"", html);
        Assert.DoesNotContain("name=\"HeardFrom\"", html);
        Assert.DoesNotContain("name=\"CountryId\"", html);
        Assert.DoesNotContain("id=\"countrySelect\"", html);

        // The country is never shown to the visitor; it is fixed server-side to Yemen. Scope the
        // check to the form itself — the site footer legitimately mentions the address "صنعاء - اليمن".
        var form = ExtractForm(html);
        var visible = System.Net.WebUtility.HtmlDecode(form);
        Assert.DoesNotContain("الدولة", visible);
        Assert.DoesNotContain("اليمن", visible);
        Assert.DoesNotContain("readonly", visible);

        // The dial code is still shown inside the phone field's prefix.
        Assert.Contains("+967", visible);

        // The fields that must remain.
        Assert.Contains("name=\"FullNameArabic\"", html);
        Assert.Contains("name=\"FullNameEnglish\"", html);
        Assert.Contains("name=\"Phone\"", html);
        Assert.Contains("site-navbar", html);
    }

    /// <summary>Returns the markup of the registration form element.</summary>
    private static string ExtractForm(string html)
    {
        var start = html.IndexOf("id=\"regForm\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "registration form (id=regForm) not found");
        var end = html.IndexOf("</form>", start, StringComparison.Ordinal);
        Assert.True(end >= 0, "closing </form> not found");
        return html[start..end];
    }

    [Fact]
    public async Task Post_without_country_email_or_heardfrom_creates_an_unresolved_guest_application()
    {
        var courseId = await _fixture.Factory.FirstOpenCourseIdAsync();
        var client = AppClient.Create(_fixture.Factory);
        var phone = "77" + Random.Shared.Next(1000000, 9999999).ToString("D7");
        var normalizedPhone = ECert.Services.PhoneNumbers.Normalize(phone)!;

        var (draftToken, otpToken) = await GuestRegistrationFlow.StartAsync(client, courseId,
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["FullNameArabic"] = "طالب اختبار",
                ["FullNameEnglish"] = "Test Student",
                ["Gender"] = "Male",
                ["Phone"] = phone
            });

        // The visitor must verify the phone before anything is persisted.
        Assert.Null(await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().FirstOrDefaultAsync(a => a.SubmittedPhone == normalizedPhone)));

        var code = _fixture.Factory.Messages.LastCodeFor(normalizedPhone);
        Assert.NotNull(code);

        var reviewHtml = System.Net.WebUtility.HtmlDecode(
            await GuestRegistrationFlow.VerifyAsync(client, courseId, draftToken, otpToken, code!));
        Assert.Contains("راجع طلبك", reviewHtml);

        var response = await GuestRegistrationFlow.SubmitAsync(client, courseId, draftToken, otpToken);
        response.EnsureSuccessStatusCode();
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("تم استلام طلبك", html);

        // No student is created or linked: the application stays explicitly unresolved.
        var student = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleOrDefaultAsync(s => s.Phone == normalizedPhone));
        Assert.Null(student);

        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking()
                .SingleOrDefaultAsync(a => a.SubmittedPhone == normalizedPhone));
        Assert.NotNull(application);
        Assert.Null(application!.StudentId);
        Assert.Equal(ECert.Models.ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
        Assert.Equal(ECert.Models.ApplicationStages.Submitted, application.Stage);
        Assert.Equal(courseId, application.CourseId);
        Assert.True(application.BatchId > 0);

        // Public submissions no longer write directly into the enrollments table.
        Assert.Null(await _fixture.Factory.FindRegistrationByPhoneAsync(normalizedPhone));
    }

    [Fact]
    public async Task Post_with_an_email_owned_by_another_unverified_student_starts_guest_verification_without_creating_a_student()
    {
        var courseId = await _fixture.Factory.FirstOpenCourseIdAsync();
        var email = $"duplicate-{Guid.NewGuid():N}@example.com";
        var existingPhone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var newPhone = "77" + Random.Shared.Next(1000000, 9999999).ToString("D7");
        var normalizedNewPhone = ECert.Services.PhoneNumbers.Normalize(newPhone)!;

        await _fixture.Factory.WithDbAsync(async db =>
        {
            db.Students.Add(new Student
            {
                StudentNumber = $"STU-{Guid.NewGuid():N}"[..30],
                FullName = "مالك البريد",
                FullNameArabic = "مالك البريد",
                FullNameEnglish = "Email Owner",
                Gender = "Male",
                Phone = existingPhone,
                Email = email,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var client = AppClient.Create(_fixture.Factory);
        var response = await client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/Register",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["FullNameArabic"] = "طالب جديد",
                ["FullNameEnglish"] = "New Student",
                ["Gender"] = "Male",
                ["Phone"] = newPhone,
                ["Email"] = email
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.True(html.Contains("تأكيد رقم الواتساب"), html);
        Assert.NotNull(_fixture.Factory.Messages.LastCodeFor(normalizedNewPhone));
        Assert.Null(await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleOrDefaultAsync(s => s.Phone == normalizedNewPhone)));
    }

    [Fact]
    public async Task Post_with_phone_from_another_country_is_rejected()
    {
        var courseId = await _fixture.Factory.FirstOpenCourseIdAsync();
        var client = AppClient.Create(_fixture.Factory);

        // A Saudi prefix (50…) is not a valid Yemeni mobile prefix.
        var response = await client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/Register",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["FullNameArabic"] = "طالب اختبار",
                ["FullNameEnglish"] = "Test Student",
                ["Gender"] = "Female",
                ["Phone"] = "501234567"
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("البادئات", html);
        Assert.Null(await _fixture.Factory.FindRegistrationByPhoneAsync("+967501234567"));
    }
}
