using System.Net;
using ClosedXML.Excel;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Focused coverage for the services extracted from the courses admin controller: the index/search
/// query, the create/edit form read model, the command write path (including the status lifecycle and
/// audit), and the Excel preview/confirm flow.
/// </summary>
[Collection(AppCollection.Name)]
public class CoursesManageServicesTests
{
    private readonly AppFixture _fixture;

    public CoursesManageServicesTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Query_service_filters_the_index_by_name()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseId = await Factory.CreateCourseAsync($"دورة بحث {marker}");
        await Factory.CreateCourseAsync($"دورة أخرى {Guid.NewGuid():N}"[..28]);

        using var scope = Factory.Services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<CoursesManageQueryService>();

        var matches = await query.GetIndexAsync(marker);
        Assert.Contains(matches, course => course.CourseId == courseId);

        var none = await query.GetIndexAsync($"no-such-{marker}");
        Assert.DoesNotContain(none, course => course.CourseId == courseId);
    }

    [Fact]
    public async Task Query_service_loads_edit_form_fields_and_options()
    {
        var name = UniqueName("دورة نموذج خدمة");
        var (courseId, instructorId) = await CreateCourseWithRelationsAsync(name);

        using var scope = Factory.Services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<CoursesManageQueryService>();

        var model = await query.GetEditAsync(courseId);

        Assert.NotNull(model);
        Assert.Contains(instructorId, model!.Course.SelectedInstructorIds);
        Assert.Equal("جهة خدمة", Assert.Single(model.Course.PartnerRows).Name);
        Assert.Equal(150m, model.Course.CertificateFeeAmount);
        Assert.NotEmpty(model.Options.Categories);
        Assert.NotEmpty(model.Options.Instructors);
    }

    [Fact]
    public async Task Command_service_creates_a_course_with_instructors_and_audit()
    {
        var (categoryId, _) = await Factory.FirstCategoryAsync();
        var (instructorId, _) = await Factory.FirstInstructorAsync();
        var name = UniqueName("دورة إنشاء خدمة");

        using var scope = Factory.Services.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<CourseCommandService>();

        var course = new Course
        {
            CourseNameArabic = name,
            CourseNameEnglish = "Service Created Course",
            CategoryId = categoryId,
            InstructorId = instructorId,
            SelectedInstructorIds = new List<int> { instructorId },
            Price = 900m,
            Status = CourseStatuses.Draft
        };

        commands.Normalize(course);
        var result = await commands.CreateAsync(
            course, image: null, Array.Empty<CoursePartnerInput>(), "service-admin");

        Assert.Equal(CourseCommandStatus.Success, result.Status);
        Assert.True(course.CourseId > 0);

        var stored = await Factory.WithDbAsync(async db => new
        {
            Course = await db.Courses.AsNoTracking().SingleAsync(c => c.CourseId == course.CourseId),
            InstructorCount = await db.CourseInstructors.CountAsync(ci => ci.CourseId == course.CourseId),
            AuditCount = await db.AuditLogs.CountAsync(a =>
                a.EntityType == "Course" && a.EntityId == course.CourseId && a.Action == "Create")
        });

        Assert.Equal(name, stored.Course.CourseNameArabic);
        Assert.Equal(1, stored.InstructorCount);
        Assert.Equal(1, stored.AuditCount);
    }

    [Fact]
    public async Task Command_service_rejects_an_invalid_status_transition_without_saving()
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("دورة حالة خدمة"));
        await Factory.WithDbAsync(async db =>
        {
            var course = await db.Courses.SingleAsync(c => c.CourseId == courseId);
            course.Status = CourseStatuses.Completed;
            await db.SaveChangesAsync();
            return true;
        });

        var (categoryId, _) = await Factory.FirstCategoryAsync();
        var (instructorId, _) = await Factory.FirstInstructorAsync();

        using var scope = Factory.Services.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<CourseCommandService>();

        var form = new Course
        {
            CourseId = courseId,
            CourseNameArabic = "دورة حالة خدمة",
            CourseNameEnglish = "Service Status Course",
            CategoryId = categoryId,
            InstructorId = instructorId,
            SelectedInstructorIds = new List<int> { instructorId },
            Price = 500m,
            Status = CourseStatuses.Draft
        };

        commands.Normalize(form);
        var result = await commands.UpdateAsync(
            form, image: null, Array.Empty<CoursePartnerInput>(), "service-admin");

        Assert.Equal(CourseCommandStatus.ValidationFailed, result.Status);
        Assert.Contains(result.Issues!, issue =>
            issue.Field == nameof(Course.Status) && issue.Message.Contains("لا يمكن تغيير حالة الدورة"));

        var persisted = await Factory.WithDbAsync(db =>
            db.Courses.Where(c => c.CourseId == courseId).Select(c => c.Status).SingleAsync());
        Assert.Equal(CourseStatuses.Completed, persisted);
    }

    [Fact]
    public async Task Import_service_previews_and_confirms_courses_from_a_workbook()
    {
        var (_, categoryName) = await Factory.FirstCategoryAsync();
        var (_, instructorName) = await Factory.FirstInstructorAsync();
        var name = UniqueName("دورة استيراد خدمة");
        var workbook = BuildCourseWorkbook(name, categoryName, instructorName, 450m);
        var upload = new CourseUpload("courses.xlsx", workbook.Length, () => new MemoryStream(workbook));

        using var scope = Factory.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<CourseImportService>();

        var prepared = await import.PreparePreviewAsync(upload);

        Assert.Equal(CourseImportPreviewStatus.Ok, prepared.Status);
        Assert.NotNull(prepared.Model.Preview);
        Assert.Equal(1, prepared.Model.Preview!.ValidRows);

        var preview = import.TakePreview(prepared.Model.Preview.Token);
        Assert.NotNull(preview);
        Assert.Null(import.TakePreview(prepared.Model.Preview.Token));

        var result = await import.ConfirmAsync(preview!, "service-admin");

        Assert.Equal(CourseImportConfirmStatus.Completed, result.Status);
        Assert.Equal(1, result.Imported);

        var courseId = await Factory.CourseIdByNameAsync(name);
        var instructorCount = await Factory.WithDbAsync(db =>
            db.CourseInstructors.CountAsync(ci => ci.CourseId == courseId));
        Assert.Equal(1, instructorCount);
    }

    [Fact]
    public async Task Export_service_includes_a_created_course()
    {
        var name = UniqueName("دورة تصدير خدمة");
        await Factory.CreateCourseAsync(name);

        using var scope = Factory.Services.CreateScope();
        var export = scope.ServiceProvider.GetRequiredService<CourseExportService>();

        var file = await export.ExportAsync();

        using var workbook = new XLWorkbook(new MemoryStream(file.Content));
        var values = workbook.Worksheets.First().CellsUsed().Select(cell => cell.GetString()).ToList();
        Assert.Contains(values, value => value == name);
        Assert.EndsWith(".xlsx", file.FileName);
    }

    [Fact]
    public async Task Editing_a_course_through_the_controller_persists_and_audits()
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("دورة تعديل تكامل"));
        var (categoryId, _) = await Factory.FirstCategoryAsync();
        var (instructorId, _) = await Factory.FirstInstructorAsync();
        var newName = UniqueName("دورة معدلة تكامل");

        var admin = await SignInAdminAsync();
        var response = await admin.PostFormAsync(
            $"/CoursesManage/Edit/{courseId}", "/CoursesManage/Edit",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["CourseNameArabic"] = newName,
                ["CourseNameEnglish"] = "Integration Edited Course",
                ["CategoryId"] = categoryId.ToString(),
                ["InstructorId"] = instructorId.ToString(),
                ["SelectedInstructorIds"] = instructorId.ToString(),
                ["Price"] = "750",
                ["Status"] = CourseStatuses.OpenForRegistration
            });

        response.EnsureSuccessStatusCode();

        var stored = await Factory.WithDbAsync(async db => new
        {
            Name = await db.Courses.Where(c => c.CourseId == courseId)
                .Select(c => c.CourseNameArabic).SingleAsync(),
            AuditCount = await db.AuditLogs.CountAsync(a =>
                a.EntityType == "Course" && a.EntityId == courseId && a.Action == "Update")
        });

        Assert.Equal(newName, stored.Name);
        Assert.True(stored.AuditCount >= 1);
    }

    private async Task<(int CourseId, int InstructorId)> CreateCourseWithRelationsAsync(string name)
    {
        var (categoryId, _) = await Factory.FirstCategoryAsync();
        var (instructorId, _) = await Factory.FirstInstructorAsync();

        return await Factory.WithDbAsync(async db =>
        {
            var course = new Course
            {
                CourseName = name,
                CourseNameArabic = name,
                CourseNameEnglish = name,
                CategoryId = categoryId,
                InstructorId = instructorId,
                Price = 500m,
                Status = CourseStatuses.Draft,
                CreatedAt = DateTime.Now
            };
            db.Courses.Add(course);
            await db.SaveChangesAsync();

            db.CourseInstructors.Add(new CourseInstructor
            {
                CourseId = course.CourseId,
                InstructorId = instructorId,
                SortOrder = 0
            });
            db.CoursePartners.Add(new CoursePartner
            {
                CourseId = course.CourseId,
                Name = "جهة خدمة",
                SortOrder = 0
            });
            db.CourseFees.Add(new CourseFee
            {
                CourseId = course.CourseId,
                Name = "رسوم الشهادة",
                FeeType = CourseFeeTypes.Certificate,
                Amount = 150m,
                IsActive = true,
                IsOptional = true
            });
            await db.SaveChangesAsync();
            return (course.CourseId, instructorId);
        });
    }

    private static byte[] BuildCourseWorkbook(
        string name, string category, string instructor, decimal price)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Data");
        string[] headers =
        {
            "اسم الدورة (عربي)", "اسم الدورة (إنجليزي)", "الفئة", "المدربون", "السعر", "الحالة"
        };
        for (var i = 0; i < headers.Length; i++)
            sheet.Cell(1, i + 1).Value = headers[i];

        sheet.Cell(2, 1).Value = name;
        sheet.Cell(2, 2).Value = "Imported Service Course";
        sheet.Cell(2, 3).Value = category;
        sheet.Cell(2, 4).Value = instructor;
        sheet.Cell(2, 5).Value = price;
        sheet.Cell(2, 6).Value = "مسودة";

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));
        return client;
    }

    private static string UniqueName(string prefix) =>
        $"{prefix} {Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 30)];
}
