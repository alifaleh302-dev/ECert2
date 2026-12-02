using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end coverage for the portal-native registration flow. The student is always signed in
/// through the real portal cookie, and the workflow underneath is the production admission service.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPortalRegistrationTests
{
    private readonly AppFixture _fixture;

    public StudentPortalRegistrationTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Authenticated_form_uses_the_portal_shell_and_not_the_public_layout()
    {
        var course = await CreateOpenCourseAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب التسجيل");

        var client = await SignInAsync(phone);
        var response = await client.GetAsync($"/portal/registration/{course.CourseId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = Decode(await response.Content.ReadAsStringAsync());

        Assert.Contains("student-manifest.webmanifest", html);
        Assert.Contains("pt-topbar", html);
        Assert.Contains("بوابة الطالب", html);
        Assert.DoesNotContain("site-navbar", html);
        Assert.DoesNotContain("site-footer", html);
        Assert.DoesNotContain("PublicCourses", html);
        Assert.DoesNotContain("الدخول إلى بوابة الطالب", html);
    }

    [Fact]
    public async Task Stored_identity_is_shown_read_only_without_editable_identity_inputs()
    {
        var course = await CreateOpenCourseAsync();
        var phone = NewPhone();
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(phone, email: email, fullName: "طالب الهوية");
        await MakeStudentCompleteAsync(seed.StudentId, "Male");
        var academic = await AssignAcademicProfileAsync(seed.StudentId, assignToStudent: true);

        var client = await SignInAsync(phone);
        var html = Decode(await client.GetStringAsync($"/portal/registration/{course.CourseId}"));

        Assert.Contains("طالب الهوية", html);
        Assert.Contains(PhoneNumbers.Normalize(phone)!, html);
        Assert.Contains(email, html);
        Assert.Contains("ذكر", html);
        Assert.Contains(academic.UniversityName, html);
        Assert.Contains(academic.CollegeName, html);
        Assert.Contains(academic.SpecializationName, html);
        Assert.Contains(academic.LevelName, html);

        Assert.Contains("href=\"/portal/profile\"", html);
        Assert.Contains("href=\"/portal/profile/contact\"", html);

        Assert.DoesNotContain("name=\"FullNameArabic\"", html);
        Assert.DoesNotContain("name=\"FullNameEnglish\"", html);
        Assert.DoesNotContain("name=\"Phone\"", html);
        Assert.DoesNotContain("name=\"Email\"", html);
        Assert.DoesNotContain("name=\"Gender\"", html);
    }

    [Fact]
    public async Task Tampered_identity_post_does_not_change_the_student_and_the_snapshot_is_authoritative()
    {
        var course = await CreateOpenCourseAsync();
        var phone = NewPhone();
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(phone, email: email, fullName: "الاسم الأصلي");
        await MakeStudentCompleteAsync(seed.StudentId, "Male");
        var academic = await AssignAcademicProfileAsync(seed.StudentId, assignToStudent: true);

        var client = await SignInAsync(phone);
        var response = await client.PostFormAsync(
            $"/portal/registration/{course.CourseId}",
            $"/portal/registration/{course.CourseId}",
            new Dictionary<string, string>
            {
                ["BatchId"] = course.BatchId.ToString(),
                ["Step"] = "Submit",
                ["Confirmed"] = "true",
                ["AcceptTerms"] = "true",
                ["FullNameArabic"] = "اسم مهاجم",
                ["FullNameEnglish"] = "Hacked Name",
                ["Gender"] = "Female",
                ["Phone"] = "779999999",
                ["Email"] = "hacked@example.com",
                ["UniversityId"] = academic.UniversityId.ToString(),
                ["CollegeId"] = academic.CollegeId.ToString(),
                ["AcademicSpecializationId"] = academic.SpecializationId.ToString(),
                ["AcademicLevel"] = academic.LevelName
            });

        Assert.StartsWith($"/portal/registration/success/",
            response.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .FirstAsync(s => s.StudentId == seed.StudentId));
        Assert.Equal("الاسم الأصلي", student.FullNameArabic);
        Assert.Equal("Portal Test Student", student.FullNameEnglish);
        Assert.Equal("Male", student.Gender);
        Assert.Equal(PhoneNumbers.Normalize(phone), student.Phone);
        Assert.Equal(email, student.Email);
        Assert.Equal(academic.UniversityId, student.UniversityId);
        Assert.Equal(academic.CollegeId, student.CollegeId);
        Assert.Equal(academic.SpecializationId, student.AcademicSpecializationId);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .FirstAsync(a => a.StudentId == seed.StudentId && a.CourseId == course.CourseId));
        Assert.Equal("الاسم الأصلي", application.SubmittedFullNameArabic);
        Assert.Equal("Portal Test Student", application.SubmittedFullNameEnglish);
        Assert.Equal("Male", application.SubmittedGender);
        Assert.Equal(PhoneNumbers.Normalize(phone), application.SubmittedPhone);
        Assert.Equal(email, application.SubmittedEmail);
        Assert.Equal(academic.UniversityName, application.SubmittedUniversityName);
        Assert.Equal(academic.CollegeName, application.SubmittedCollegeName);
        Assert.Equal(academic.SpecializationName, application.SubmittedSpecializationName);

        var tampered = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .AnyAsync(s => s.Phone == "+967779999999" || s.Email == "hacked@example.com"));
        Assert.False(tampered);
    }

    [Fact]
    public async Task Guest_public_registration_form_still_renders_the_public_editable_layout()
    {
        var course = await CreateOpenCourseAsync();
        var client = AppClient.Create(Factory);

        var html = Decode(await client.GetStringAsync($"/Registration/Register?courseId={course.CourseId}"));

        Assert.Contains("id=\"regForm\"", html);
        Assert.Contains("name=\"FullNameArabic\"", html);
        Assert.Contains("name=\"FullNameEnglish\"", html);
        Assert.Contains("name=\"Phone\"", html);
        Assert.Contains("site-navbar", html);
    }

    [Fact]
    public async Task Missing_academic_data_is_completed_inline_and_saved_to_the_student()
    {
        var course = await CreateOpenCourseAsync(requiresAcademic: true);
        var academic = await CreateAcademicCatalogAsync();
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب أكاديمي");
        await MakeStudentCompleteAsync(seed.StudentId, "Female");

        var client = await SignInAsync(phone);
        var form = Decode(await client.GetStringAsync($"/portal/registration/{course.CourseId}"));
        Assert.Contains("أكمل بياناتك", form);
        Assert.Contains("name=\"UniversityId\"", form);
        Assert.Contains("name=\"CollegeId\"", form);
        Assert.Contains("name=\"AcademicSpecializationId\"", form);
        Assert.Contains("name=\"AcademicLevel\"", form);

        var response = await client.PostFormAsync(
            $"/portal/registration/{course.CourseId}",
            $"/portal/registration/{course.CourseId}",
            new Dictionary<string, string>
            {
                ["BatchId"] = course.BatchId.ToString(),
                ["Step"] = "Submit",
                ["Confirmed"] = "true",
                ["AcceptTerms"] = "true",
                ["UniversityId"] = academic.UniversityId.ToString(),
                ["CollegeId"] = academic.CollegeId.ToString(),
                ["AcademicSpecializationId"] = academic.SpecializationId.ToString(),
                ["AcademicLevel"] = academic.LevelName
            });

        Assert.StartsWith($"/portal/registration/success/",
            response.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .FirstAsync(s => s.StudentId == seed.StudentId));
        Assert.Equal(academic.UniversityId, student.UniversityId);
        Assert.Equal(academic.CollegeId, student.CollegeId);
        Assert.Equal(academic.SpecializationId, student.AcademicSpecializationId);
        Assert.Equal(academic.LevelName, student.AcademicLevel);
        Assert.Equal(academic.UniversityName, student.UniversityNameSnapshot);
        Assert.Equal(academic.CollegeName, student.CollegeNameSnapshot);
        Assert.Equal(academic.SpecializationName, student.SpecializationNameSnapshot);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .FirstAsync(a => a.StudentId == seed.StudentId && a.CourseId == course.CourseId));
        Assert.Equal(academic.UniversityName, application.SubmittedUniversityName);
        Assert.Equal(academic.LevelName, application.SubmittedAcademicLevel);
    }

    [Fact]
    public async Task Missing_english_name_and_gender_are_completed_inline_and_saved()
    {
        var course = await CreateOpenCourseAsync();
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب ناقص");
        await Factory.WithDbAsync(async db =>
        {
            var student = await db.Students.FirstAsync(s => s.StudentId == seed.StudentId);
            student.FullNameEnglish = null;
            student.Gender = null;
            await db.SaveChangesAsync();
            return true;
        });

        var client = await SignInAsync(phone);
        var form = Decode(await client.GetStringAsync($"/portal/registration/{course.CourseId}"));
        Assert.Contains("أكمل بياناتك", form);
        Assert.Contains("name=\"FullNameEnglish\"", form);
        Assert.Contains("name=\"Gender\"", form);
        Assert.DoesNotContain("name=\"FullNameArabic\"", form);

        var response = await client.PostFormAsync(
            $"/portal/registration/{course.CourseId}",
            $"/portal/registration/{course.CourseId}",
            new Dictionary<string, string>
            {
                ["BatchId"] = course.BatchId.ToString(),
                ["Step"] = "Submit",
                ["Confirmed"] = "true",
                ["AcceptTerms"] = "true",
                ["FullNameEnglish"] = "Completed English Name",
                ["Gender"] = "Female"
            });

        Assert.StartsWith($"/portal/registration/success/",
            response.RequestMessage?.RequestUri?.AbsolutePath);

        var updated = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .FirstAsync(s => s.StudentId == seed.StudentId));
        Assert.Equal("Completed English Name", updated.FullNameEnglish);
        Assert.Equal("Female", updated.Gender);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .FirstAsync(a => a.StudentId == seed.StudentId && a.CourseId == course.CourseId));
        Assert.Equal("Completed English Name", application.SubmittedFullNameEnglish);
        Assert.Equal("Female", application.SubmittedGender);
    }

    [Fact]
    public async Task Review_then_confirm_creates_the_application_and_lands_on_the_portal_success_page()
    {
        var course = await CreateOpenCourseAsync(price: 600m, certificateFee: true);
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب المراجعة");
        await MakeStudentCompleteAsync(seed.StudentId, "Male");

        var client = await SignInAsync(phone);
        var fields = new Dictionary<string, string>
        {
            ["BatchId"] = course.BatchId.ToString(),
            ["Step"] = "Review",
            ["AcceptTerms"] = "true",
            ["WantsCertificate"] = "true",
            ["HeardFrom"] = "منصة التواصل"
        };

        var reviewResponse = await client.PostFormAsync(
            $"/portal/registration/{course.CourseId}",
            $"/portal/registration/{course.CourseId}",
            fields);
        Assert.Equal(HttpStatusCode.OK, reviewResponse.StatusCode);
        var review = Decode(await reviewResponse.Content.ReadAsStringAsync());
        Assert.Contains("مراجعة الطلب", review);
        Assert.Contains("تأكيد وإرسال الطلب", review);
        Assert.Contains("600", review);
        Assert.Contains("100", review);
        Assert.Contains(course.CourseName, review);

        var submitFields = new Dictionary<string, string>
        {
            ["BatchId"] = course.BatchId.ToString(),
            ["Step"] = "Submit",
            ["Confirmed"] = "true",
            ["AcceptTerms"] = "true",
            ["WantsCertificate"] = "true",
            ["HeardFrom"] = "منصة التواصل"
        };
        var successResponse = await client.PostFormAsync(
            $"/portal/registration/{course.CourseId}",
            $"/portal/registration/{course.CourseId}",
            submitFields);

        var successPath = successResponse.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
        Assert.StartsWith("/portal/registration/success/", successPath);
        var success = Decode(await successResponse.Content.ReadAsStringAsync());

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .FirstAsync(a => a.StudentId == seed.StudentId && a.CourseId == course.CourseId));
        Assert.Contains(application.ApplicationNumber, success);
        Assert.Contains("العودة إلى دوراتي", success);
        Assert.Contains("عرض الطلب", success);
        Assert.DoesNotContain("site-navbar", success);
        Assert.DoesNotContain("site-footer", success);
        Assert.DoesNotContain("الدخول إلى بوابة الطالب", success);

        var certificateFee = await Factory.WithDbAsync(db => db.ApplicationFees.AsNoTracking()
            .FirstOrDefaultAsync(f => f.ApplicationId == application.ApplicationId &&
                                      f.FeeType == CourseFeeTypes.Certificate));
        Assert.NotNull(certificateFee);
        Assert.True(certificateFee!.IsSelected);
    }

    [Fact]
    public async Task Registration_pages_send_no_store_headers()
    {
        var course = await CreateOpenCourseAsync();
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الكاش");

        var client = await SignInAsync(phone);
        var response = await client.GetAsync($"/portal/registration/{course.CourseId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty);
        Assert.Contains("no-cache", response.Headers.CacheControl?.ToString() ?? string.Empty);
        Assert.Contains("no-cache", response.Headers.Pragma?.ToString() ?? string.Empty);
    }

    [Fact]
    public async Task Service_worker_excludes_the_registration_subtree_from_portal_cache()
    {
        var client = AppClient.Create(Factory);
        var worker = await client.GetStringAsync("/sw.js");

        Assert.Contains("'/portal/registration'", worker);
        Assert.Contains("path.startsWith('/portal/registration/')", worker);
    }

    [Fact]
    public async Task Portal_index_and_events_links_point_to_the_portal_registration_route()
    {
        var categoryId = await CreateCategoryAsync();
        var enrolledCourse = await CreateOpenCourseAsync(categoryId: categoryId, name: "دورة مسجلة");
        var suggestedCourse = await CreateOpenCourseAsync(categoryId: categoryId, name: "دورة مقترحة");

        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الروابط", courseId: enrolledCourse.CourseId);

        var client = await SignInAsync(phone);
        var index = Decode(await client.GetStringAsync("/portal"));
        var events = Decode(await client.GetStringAsync("/portal/events"));

        Assert.Contains($"/portal/registration/{suggestedCourse.CourseId}", index);
        Assert.Contains($"/portal/registration/{suggestedCourse.CourseId}", events);
        Assert.DoesNotContain("/Registration/Register", index);
        Assert.DoesNotContain("/Registration/Register", events);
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

    private async Task MakeStudentCompleteAsync(int studentId, string gender)
    {
        await Factory.WithDbAsync(async db =>
        {
            var student = await db.Students.FirstAsync(s => s.StudentId == studentId);
            student.Gender = gender;
            await db.SaveChangesAsync();
            return true;
        });
    }

    private async Task<AcademicSetup> CreateAcademicCatalogAsync()
    {
        return await Factory.WithDbAsync(async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var university = new University { UniversityName = $"جامعة اختبار {suffix}" };
            db.Universities.Add(university);
            await db.SaveChangesAsync();

            var college = new College
            {
                UniversityId = university.UniversityId,
                CollegeName = $"كلية اختبار {suffix}"
            };
            db.Colleges.Add(college);
            await db.SaveChangesAsync();

            var specialization = new AcademicSpecialization
            {
                CollegeId = college.CollegeId,
                SpecializationName = $"تخصص اختبار {suffix}"
            };
            db.AcademicSpecializations.Add(specialization);
            await db.SaveChangesAsync();

            var level = new AcademicLevelOption
            {
                AcademicSpecializationId = specialization.AcademicSpecializationId,
                LevelName = "المستوى الأول",
                SortOrder = 1
            };
            db.AcademicLevelOptions.Add(level);
            await db.SaveChangesAsync();

            return new AcademicSetup(
                university.UniversityId,
                university.UniversityName,
                college.CollegeId,
                college.CollegeName,
                specialization.AcademicSpecializationId,
                specialization.SpecializationName,
                level.LevelName);
        });
    }

    private async Task<AcademicSetup> AssignAcademicProfileAsync(int studentId, bool assignToStudent)
    {
        var academic = await CreateAcademicCatalogAsync();
        if (assignToStudent)
        {
            await Factory.WithDbAsync(async db =>
            {
                var student = await db.Students.FirstAsync(s => s.StudentId == studentId);
                student.UniversityId = academic.UniversityId;
                student.UniversityNameSnapshot = academic.UniversityName;
                student.CollegeId = academic.CollegeId;
                student.CollegeNameSnapshot = academic.CollegeName;
                student.AcademicSpecializationId = academic.SpecializationId;
                student.SpecializationNameSnapshot = academic.SpecializationName;
                student.AcademicLevel = academic.LevelName;
                await db.SaveChangesAsync();
                return true;
            });
        }

        return academic;
    }

    private async Task<int> CreateCategoryAsync()
    {
        return await Factory.WithDbAsync(async db =>
        {
            var category = new Category
            {
                CategoryName = $"فئة اختبار {Guid.NewGuid():N}"[..30],
                IsActive = true
            };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            return category.CategoryId;
        });
    }

    private async Task<PortalCourseSetup> CreateOpenCourseAsync(
        bool requiresAcademic = false,
        decimal price = 500m,
        bool certificateFee = false,
        int? categoryId = null,
        string name = "دورة اختبار البوابة")
    {
        return await Factory.WithDbAsync(async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var resolvedCategoryId = categoryId ?? (await db.Categories.Select(c => c.CategoryId).FirstAsync());
            var instructorId = await db.Instructors.Select(i => i.InstructorId).FirstAsync();

            var course = new Course
            {
                CourseName = $"{name} {suffix}",
                CourseNameArabic = $"{name} {suffix}",
                CourseNameEnglish = $"Portal Registration {suffix}",
                CategoryId = resolvedCategoryId,
                InstructorId = instructorId,
                Price = price,
                RequiresAcademicDetails = requiresAcademic,
                Status = CourseStatuses.OpenForRegistration,
                StartDate = DateTime.Today.AddDays(14),
                CreatedAt = DateTime.Now
            };
            db.Courses.Add(course);
            await db.SaveChangesAsync();

            var batch = new CourseBatch
            {
                CourseId = course.CourseId,
                BatchCode = $"PR-{suffix}",
                Name = "دفعة اختبار البوابة",
                StartDate = DateTime.Today.AddDays(10),
                EndDate = DateTime.Today.AddDays(40),
                Capacity = 20,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);

            if (certificateFee)
            {
                db.CourseFees.Add(new CourseFee
                {
                    CourseId = course.CourseId,
                    Name = "رسوم الشهادة",
                    FeeType = CourseFeeTypes.Certificate,
                    Amount = 100m,
                    IsOptional = true,
                    IsActive = true
                });
            }

            await db.SaveChangesAsync();

            return new PortalCourseSetup(course.CourseId, batch.BatchId, course.CourseNameArabic!);
        });
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"portal-registration-{Guid.NewGuid():N}@example.com";

    private sealed record PortalCourseSetup(int CourseId, int BatchId, string CourseName);

    private sealed record AcademicSetup(
        int UniversityId,
        string UniversityName,
        int CollegeId,
        string CollegeName,
        int SpecializationId,
        string SpecializationName,
        string LevelName);
}
