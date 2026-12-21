using System.Net;
using System.Text.Json;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Staff intake lives in the POS till (<c>/Pos/CreateRegistration</c>): a user holding
/// <c>manage-applications</c> registers a student, the request is approved at once and the
/// enrollment plus invoice are created. Visitor submissions keep their review step, so a pending
/// request is never silently approved from the till. Read-only users and registration-only roles
/// must not reach the intake.
/// </summary>
[Collection(AppCollection.Name)]
public class TraineeManagementTests
{
    private const string UserPassword = "User@12345";
    private readonly AppFixture _fixture;

    public TraineeManagementTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Manager_registers_a_new_trainee_from_the_till()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة إضافة {Guid.NewGuid():N}"[..24]);
        var batchId = await CreateOpenBatchAsync(courseId);
        var chain = await CreateAcademicChainAsync();
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var name = $"متدرب جديد {Guid.NewGuid():N}"[..24];
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";

        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration", new Dictionary<string, string>
        {
            ["FullNameArabic"] = name,
            ["Phone"] = phone,
            ["Gender"] = "Male",
            ["Email"] = $"trainee-{Guid.NewGuid():N}@example.com",
            ["BatchId"] = batchId.ToString(),
            ["UniversityId"] = chain.UniversityId.ToString(),
            ["CollegeId"] = chain.CollegeId.ToString(),
            ["AcademicSpecializationId"] = chain.SpecializationId.ToString(),
            ["AcademicLevelOptionId"] = chain.LevelId.ToString()
        });

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.False(json.RootElement.GetProperty("review").GetBoolean());

        var application = await LoadApplicationAsync(name);
        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.Equal(courseId, application.CourseId);
        Assert.Equal(batchId, application.BatchId);
        Assert.Equal(phone, application.SubmittedPhone);
        Assert.StartsWith("APP-", application.ApplicationNumber);
        Assert.Equal(chain.UniversityName, application.SubmittedUniversityName);
        Assert.Equal(chain.CollegeName, application.SubmittedCollegeName);
        Assert.Equal(chain.SpecializationName, application.SubmittedSpecializationName);
        Assert.Equal(chain.Level, application.SubmittedAcademicLevel);
        Assert.NotNull(application.EnrollmentId);

        var student = await LoadStudentAsync(application.StudentId!.Value);
        Assert.Equal(name, student.FullNameArabic);
        Assert.Equal(chain.UniversityName, student.UniversityNameSnapshot);

        var invoiceCount = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.CountAsync(i => i.RegistrationId == application.EnrollmentId));
        Assert.Equal(1, invoiceCount);
    }

    [Fact]
    public async Task Till_registration_creates_an_enrollment_and_invoice()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة اعتماد {Guid.NewGuid():N}"[..24]);
        var batchId = await CreateOpenBatchAsync(courseId);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var name = $"متدرب معتمد {Guid.NewGuid():N}"[..24];
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";

        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration", new Dictionary<string, string>
        {
            ["FullNameArabic"] = name,
            ["Phone"] = phone,
            ["Gender"] = "Female",
            ["BatchId"] = batchId.ToString()
        });
        response.EnsureSuccessStatusCode();

        var application = await LoadApplicationAsync(name);
        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.NotNull(application.EnrollmentId);

        var registration = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == application.EnrollmentId));
        Assert.Equal(EnrollmentStatuses.PendingPayment, registration.Status);
        Assert.Equal(application.StudentId, registration.StudentId);
        Assert.Equal(batchId, registration.BatchId);
        Assert.Null(registration.AcceptedDate);

        var invoiceCount = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.CountAsync(i => i.RegistrationId == registration.RegistrationId));
        Assert.Equal(1, invoiceCount);
    }

    [Fact]
    public async Task Till_distinguishes_uncapped_batches_from_full_batches_and_registers_in_uncapped_batch()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"000 دفعات اختبار {Guid.NewGuid():N}"[..30]);
        var uncapped = await CreateOpenBatchAsync(courseId, capacity: 0);
        var limited = await CreateOpenBatchAsync(courseId, capacity: 3);
        var full = await CreateOpenBatchAsync(courseId, capacity: 1);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);

        async Task RegisterAsync(int batchId)
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            using var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration",
                new Dictionary<string, string>
                {
                    ["FullNameArabic"] = $"متدرب اختبار {suffix}",
                    ["Phone"] = $"+9677{Random.Shared.Next(10000000, 99999999)}",
                    ["Gender"] = "Female",
                    ["BatchId"] = batchId.ToString()
                });
            response.EnsureSuccessStatusCode();
            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(result.RootElement.GetProperty("review").GetBoolean());
            Assert.False(result.RootElement.GetProperty("waitlisted").GetBoolean());
            var application = await LoadApplicationAsync($"متدرب اختبار {suffix}");
            var panelUrl = $"/Applications?reviewId={application.ApplicationId}";
            Assert.Equal(panelUrl, result.RootElement.GetProperty("detailsUrl").GetString());
            Assert.Contains($"data-application-review=\"{application.ApplicationId}\"", await manager.GetStringAsync(panelUrl));
        }

        await RegisterAsync(full);
        await RegisterAsync(uncapped);
        await RegisterAsync(limited);

        var html = await manager.GetStringAsync($"/Pos?mode=register&courseId={courseId}&batchId={uncapped}");
        const string dataStart = "registrationCourses: ";
        var start = html.IndexOf(dataStart, StringComparison.Ordinal);
        Assert.True(start >= 0, "POS registration courses were not rendered.");
        start += dataStart.Length;
        var end = html.IndexOf('\n', start);
        Assert.True(end > start, "POS registration courses were incomplete.");
        using var data = JsonDocument.Parse(html[start..end].TrimEnd().TrimEnd(','));
        var batches = data.RootElement.EnumerateArray()
            .Single(c => c.GetProperty("courseId").GetInt32() == courseId)
            .GetProperty("batches").EnumerateArray()
            .ToDictionary(b => b.GetProperty("batchId").GetInt32());

        Assert.Equal(JsonValueKind.Null, batches[uncapped].GetProperty("seats").ValueKind);
        Assert.False(batches[uncapped].GetProperty("isFull").GetBoolean());
        Assert.Equal(2, batches[limited].GetProperty("seats").GetInt32());
        Assert.False(batches[limited].GetProperty("isFull").GetBoolean());
        Assert.Equal(0, batches[full].GetProperty("seats").GetInt32());
        Assert.True(batches[full].GetProperty("isFull").GetBoolean());

        await RegisterAsync(uncapped);
        Assert.Equal(2, await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.CountAsync(r => r.BatchId == uncapped)));
    }

    [Fact]
    public async Task Inconsistent_academic_chain_is_rejected()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة أكاديمية {Guid.NewGuid():N}"[..24]);
        var batchId = await CreateOpenBatchAsync(courseId);
        var first = await CreateAcademicChainAsync();
        var second = await CreateAcademicChainAsync();
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);

        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration", new Dictionary<string, string>
        {
            ["FullNameArabic"] = "سلسلة خاطئة",
            ["Phone"] = "0772222222",
            ["Gender"] = "Male",
            ["BatchId"] = batchId.ToString(),
            ["UniversityId"] = first.UniversityId.ToString(),
            ["CollegeId"] = second.CollegeId.ToString(),
            ["AcademicSpecializationId"] = second.SpecializationId.ToString(),
            ["AcademicLevelOptionId"] = second.LevelId.ToString()
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("لا تنتمي إلى الجامعة", json.RootElement.GetProperty("error").GetString());

        var created = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AnyAsync(a => a.SubmittedFullNameArabic == "سلسلة خاطئة"));
        Assert.False(created);
    }

    [Fact]
    public async Task Read_only_user_cannot_reach_the_intake_forms()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة قراءة {Guid.NewGuid():N}"[..24]);
        await CreateOpenBatchAsync(courseId);
        var viewer = await SignInWithPermissionsAsync(AdminPermissions.ViewApplications);

        Assert.True(await viewer.IsDeniedAsync("/Applications/Create"));

        var list = WebUtility.HtmlDecode(await viewer.GetStringAsync("/Applications"));
        Assert.DoesNotContain("mode=register", list);
        Assert.DoesNotContain("تسجيل طالب موجود", list);
    }

    [Fact]
    public async Task Manager_sees_the_add_entry_point()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة أزرار {Guid.NewGuid():N}"[..24]);
        await CreateOpenBatchAsync(courseId);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);

        var list = WebUtility.HtmlDecode(await manager.GetStringAsync("/Applications"));
        Assert.Contains("mode=register", list);
        Assert.Contains("تسجيل طالب موجود", list);
    }

    [Fact]
    public async Task Registration_only_role_cannot_use_the_intake_forms()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة قيود {Guid.NewGuid():N}"[..24]);
        await CreateOpenBatchAsync(courseId);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageRegistrations);

        Assert.True(await manager.IsDeniedAsync("/Applications/Create"));
        var list = WebUtility.HtmlDecode(await manager.GetStringAsync("/Applications"));
        Assert.DoesNotContain("mode=register", list);
    }

    [Fact]
    public async Task Existing_student_is_reused_by_phone_instead_of_duplicated()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة هوية {Guid.NewGuid():N}"[..24]);
        var batchId = await CreateOpenBatchAsync(courseId);
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";

        var studentId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-{Guid.NewGuid():N}"[..18],
                FullName = "طالب قائم",
                FullNameArabic = "طالب قائم",
                FullNameEnglish = "Existing Student",
                Gender = "Male",
                Phone = phone,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();
            return student.StudentId;
        });

        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);

        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration", new Dictionary<string, string>
        {
            ["FullNameArabic"] = "طالب قائم",
            ["Phone"] = phone,
            ["Gender"] = "Male",
            ["BatchId"] = batchId.ToString()
        });
        response.EnsureSuccessStatusCode();

        var application = await _fixture.Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.CourseId == courseId));
        Assert.Equal(studentId, application.StudentId);
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == phone)));
    }

    [Fact]
    public async Task Manager_moves_an_existing_enrollment_to_another_batch()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة نقل {Guid.NewGuid():N}"[..24]);
        var firstBatchId = await CreateOpenBatchAsync(courseId);
        var secondBatchId = await CreateOpenBatchAsync(courseId);
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, courseId: courseId);
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.StudentId == seed.StudentId);
            registration.BatchId = firstBatchId;
            await db.SaveChangesAsync();
            return true;
        });

        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration",
            new Dictionary<string, string>
            {
                ["StudentId"] = seed.StudentId.ToString(),
                ["BatchId"] = secondBatchId.ToString()
            });

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("transferred").GetBoolean());

        var moved = await _fixture.Factory.WithDbAsync(db => db.Registrations.AsNoTracking()
            .SingleAsync(r => r.StudentId == seed.StudentId));
        Assert.Equal(secondBatchId, moved.BatchId);
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.Applications
            .CountAsync(a => a.StudentId == seed.StudentId && a.CourseId == courseId)));
    }

    [Fact]
    public async Task Manager_registers_an_existing_student_by_id_without_duplicating()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة موجود {Guid.NewGuid():N}"[..24]);
        var batchId = await CreateOpenBatchAsync(courseId);
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var studentId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-{Guid.NewGuid():N}"[..18],
                FullName = "طالب موجود",
                FullNameArabic = "طالب موجود",
                FullNameEnglish = "Existing Student",
                Gender = "Male",
                Phone = phone,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();
            return student.StudentId;
        });

        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var response = await manager.PostFormAsync("/Pos", "/Pos/CreateRegistration",
            new Dictionary<string, string>
            {
                ["StudentId"] = studentId.ToString(),
                ["BatchId"] = batchId.ToString()
            });

        response.EnsureSuccessStatusCode();
        var application = await _fixture.Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.StudentId == studentId && a.CourseId == courseId));
        Assert.Equal(batchId, application.BatchId);
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == phone)));
    }

    [Fact]
    public async Task Admin_can_verify_an_unverified_student_and_release_notifications()
    {
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب بانتظار التوثيق");
        var notificationId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var notification = new AppNotification
            {
                Recipient = "طالب بانتظار التوثيق",
                StudentId = seed.StudentId,
                PhoneNumber = phone,
                NotificationType = NotificationTypes.PaymentReminder,
                Message = "رسالة معلّقة",
                Channel = NotificationChannels.WhatsApp,
                Status = "AwaitingVerification",
                CreatedAt = DateTime.Now
            };
            db.Notifications.Add(notification);
            await db.SaveChangesAsync();
            return notification.NotificationId;
        });

        var admin = await SignInAdminAsync();
        var response = await admin.PostFormAsync($"/Students/Details/{seed.StudentId}",
            $"/Students/VerifyAccount?id={seed.StudentId}", new Dictionary<string, string>());
        response.EnsureSuccessStatusCode();
        Assert.Equal($"/Students/Details/{seed.StudentId}",
            response.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await LoadStudentAsync(seed.StudentId);
        Assert.NotNull(student.PhoneVerifiedAt);
        var notificationStatus = await _fixture.Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationId == notificationId).Select(n => n.Status).SingleAsync());
        Assert.NotEqual("AwaitingVerification", notificationStatus);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<AppClient> SignInWithPermissionsAsync(params string[] permissionNames)
    {
        var admin = await SignInAdminAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور متدربين {suffix}";
        var username = $"trainee{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await _fixture.Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار إدارة المتدربين")
        };
        roleFields.AddRange(permissionIds.Select(id => new KeyValuePair<string, string>("PermissionIds", id.ToString())));
        (await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields)).EnsureSuccessStatusCode();

        var roleId = await _fixture.Factory.RoleIdAsync(roleName);
        var userFields = new List<KeyValuePair<string, string>>
        {
            new("Username", username),
            new("FullName", "مسؤول المتدربين"),
            new("Email", $"{username}@example.com"),
            new("Phone", "0500000000"),
            new("Password", UserPassword),
            new("RoleId", roleId.ToString())
        };
        (await admin.PostFormAsync("/Users/Create", "/Users/Create", userFields)).EnsureSuccessStatusCode();

        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync(username, UserPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private Task<int> CreateOpenBatchAsync(int courseId, int capacity = 10) =>
        _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اختبار",
                Capacity = capacity,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

    private async Task<Application> LoadApplicationAsync(string name)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var application = await db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.SubmittedFullNameArabic == name);
        Assert.NotNull(application);
        return application!;
    }

    private async Task<Student> LoadStudentAsync(int studentId)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        return await db.Students.AsNoTracking().SingleAsync(s => s.StudentId == studentId);
    }

    private sealed record AcademicChain(int UniversityId, string UniversityName, int CollegeId,
        string CollegeName, int SpecializationId, string SpecializationName, int LevelId, string Level);

    private async Task<AcademicChain> CreateAcademicChainAsync()
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..6];

        var university = new University { UniversityName = $"جامعة {suffix}" };
        db.Universities.Add(university);
        await db.SaveChangesAsync();

        var college = new College { UniversityId = university.UniversityId, CollegeName = $"كلية {suffix}" };
        db.Colleges.Add(college);
        await db.SaveChangesAsync();

        var specialization = new AcademicSpecialization
        {
            CollegeId = college.CollegeId,
            SpecializationName = $"تخصص {suffix}"
        };
        db.AcademicSpecializations.Add(specialization);
        await db.SaveChangesAsync();

        var level = $"مستوى {suffix}";
        var levelOption = new AcademicLevelOption
        {
            AcademicSpecializationId = specialization.AcademicSpecializationId,
            LevelName = level,
            SortOrder = 1
        };
        db.AcademicLevelOptions.Add(levelOption);
        await db.SaveChangesAsync();

        return new AcademicChain(university.UniversityId, university.UniversityName,
            college.CollegeId, college.CollegeName,
            specialization.AcademicSpecializationId, specialization.SpecializationName,
            levelOption.AcademicLevelOptionId, level);
    }
}
