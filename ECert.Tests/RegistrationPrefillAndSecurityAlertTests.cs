using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end coverage for the two registration identity flows: pre-filling a signed-in student's
/// form, and warning an existing account owner when an anonymous visitor submits with their phone.
/// </summary>
[Collection(AppCollection.Name)]
public class RegistrationPrefillAndSecurityAlertTests
{
    private readonly AppFixture _fixture;

    public RegistrationPrefillAndSecurityAlertTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Signed_in_student_gets_a_prefilled_registration_form()
    {
        var phone = NewPhone();
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(phone, email: email, fullName: "طالب معبأ");
        var (universityId, collegeId, specializationId, level) = await AssignAcademicProfileAsync(seed.StudentId);
        var courseId = await Factory.FirstOpenCourseIdAsync();

        var client = AppClient.Create(Factory);
        var loginToken = await client.FetchTokenAsync("/portal/login");
        var login = await client.PostFormWithTokenAsync(loginToken, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });
        Assert.Equal("/portal", login.RequestMessage?.RequestUri?.AbsolutePath);

        var html = System.Net.WebUtility.HtmlDecode(
            await client.GetStringAsync($"/Registration/Register?courseId={courseId}"));

        Assert.Contains("value=\"طالب معبأ\"", html);
        Assert.Contains($"value=\"{LocalPhone(phone)}\"", html);
        Assert.Contains($"value=\"{email}\"", html);
        Assert.Contains($"value=\"{universityId}\"", html);
        Assert.Contains($"value=\"{collegeId}\"", html);
        Assert.Contains($"value=\"{specializationId}\"", html);
        Assert.Contains($"data-selected=\"{level}\"", html);
        Assert.DoesNotContain("لديك حساب طالب بالفعل", html);
    }

    [Fact]
    public async Task Guest_submission_for_an_existing_phone_sends_a_security_alert_and_keeps_identity()
    {
        var phone = NewPhone();
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(phone, email: email, fullName: "مالك الحساب");
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var courseName = await Factory.WithDbAsync(db =>
            db.Courses.Where(c => c.CourseId == courseId).Select(c => c.CourseNameArabic).FirstAsync());

        var client = AppClient.Create(Factory);
        var response = await client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/Register",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["FullNameArabic"] = "اسم من النموذج العام",
                ["FullNameEnglish"] = "Public Applicant",
                ["Gender"] = "Male",
                ["Phone"] = LocalPhone(phone),
                ["Email"] = email
            });
        response.EnsureSuccessStatusCode();
        var responseHtml = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("تم استلام طلبك", responseHtml);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Include(a => a.Student)
            .FirstOrDefaultAsync(a => a.StudentId == seed.StudentId && a.CourseId == courseId));
        Assert.NotNull(application);
        Assert.Equal(seed.StudentId, application!.StudentId);

        var alerts = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == "ApplicationSecurityAlert" &&
                        n.RelatedEntityType == "Application" &&
                        n.RelatedEntityId == application.ApplicationId)
            .ToListAsync());
        Assert.NotEmpty(alerts);
        Assert.Contains(alerts, n => n.Message.Contains(application.ApplicationNumber, StringComparison.Ordinal));
        Assert.Contains(alerts, n => n.Message.Contains(courseName!, StringComparison.Ordinal));
        Assert.Contains(alerts, n => n.Message.Contains("إذا لم تكن أنت", StringComparison.Ordinal));
        Assert.Contains(Factory.Messages.Sent, m =>
            m.Channel == "Email" &&
            m.Destination == email &&
            m.Code.Contains(application.ApplicationNumber, StringComparison.Ordinal));

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .FirstAsync(s => s.StudentId == seed.StudentId));
        Assert.Equal("مالك الحساب", student.FullNameArabic);
        Assert.Equal(email, student.Email);
        Assert.Equal(PhoneNumbers.Normalize(phone), student.Phone);
    }

    private async Task<(int UniversityId, int CollegeId, int SpecializationId, string Level)> AssignAcademicProfileAsync(int studentId)
    {
        return await Factory.WithDbAsync(async db =>
        {
            var student = await db.Students.FirstAsync(s => s.StudentId == studentId);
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

            student.UniversityId = university.UniversityId;
            student.CollegeId = college.CollegeId;
            student.AcademicSpecializationId = specialization.AcademicSpecializationId;
            student.AcademicLevel = level.LevelName;
            await db.SaveChangesAsync();

            return (university.UniversityId, college.CollegeId, specialization.AcademicSpecializationId, level.LevelName);
        });
    }

    private static string LocalPhone(string e164) =>
        e164.StartsWith("+967", StringComparison.Ordinal) ? e164[4..] : e164.TrimStart('+');

    private static readonly string[] MobilePrefixes = { "70", "71", "73", "74", "75", "77", "78" };

    private static string NewPhone() =>
        "+967" + MobilePrefixes[Random.Shared.Next(MobilePrefixes.Length)] + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"registration.{Guid.NewGuid():N}@example.com";
}
