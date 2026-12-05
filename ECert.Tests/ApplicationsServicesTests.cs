using System.Net;
using ClosedXML.Excel;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using ECert.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Focused coverage for the admissions services extracted from the controller: the query filters,
/// the Excel preview/confirm token flow, and the list/export agreement that the refactor must keep.
/// </summary>
[Collection(AppCollection.Name)]
public class ApplicationsServicesTests
{
    private readonly AppFixture _fixture;

    public ApplicationsServicesTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Query_service_applies_stage_search_and_course_scope()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة استعلام"));
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة أخرى"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.Open, capacity: 10);
        var marker = UniqueName("Query");
        var first = await SubmitAsync(batchId, $"{marker} First");
        var second = await SubmitAsync(batchId, $"{marker} Second");

        using var scope = _fixture.Factory.Services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<ApplicationsQueryService>();

        var result = await query.GetIndexAsync(
            new ApplicationFilter(ApplicationStages.Submitted, batchId, courseId, marker, 1, 25),
            new[] { courseId });

        Assert.Equal(2, result.Page.TotalCount);
        Assert.Equal(2, result.Page.Items.Count);
        Assert.All(result.Page.Items, application => Assert.Equal(courseId, application.CourseId));
        Assert.Equal(2, result.Counts[ApplicationStages.Submitted]);
        Assert.Contains(result.Page.Items, application => application.ApplicationId == first.ApplicationId);
        Assert.Contains(result.Page.Items, application => application.ApplicationId == second.ApplicationId);

        var outOfScope = await query.GetIndexAsync(
            new ApplicationFilter(null, batchId, courseId, marker, 1, 25),
            new[] { otherCourseId });

        Assert.Equal(0, outOfScope.Page.TotalCount);
    }

    [Fact]
    public async Task Query_service_loads_the_detail_relations_the_view_reads()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تفاصيل خدمة"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.InProgress, capacity: 5);
        var application = await SubmitAsync(batchId, UniqueName("طالب تفاصيل خدمة"));

        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        await workflow.ApproveAsync(application.ApplicationId, "test-admin");

        var query = scope.ServiceProvider.GetRequiredService<ApplicationsQueryService>();
        var details = await query.GetDetailsAsync(application.ApplicationId);

        Assert.NotNull(details);
        Assert.NotNull(details!.Application.Student);
        Assert.NotNull(details.Application.Batch);
        Assert.NotNull(details.Application.Course);
        Assert.NotNull(details.Application.Enrollment);
        Assert.NotNull(details.Application.Enrollment!.Invoice);
        Assert.DoesNotContain(details.TransferBatches, batch => batch.BatchId == batchId);
    }

    [Fact]
    public async Task Import_preview_flags_in_file_duplicates_invalid_rows_and_existing_applications()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة استيراد خدمة"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.Open, capacity: 10);
        var existingPhone = UniquePhone();
        await SubmitAsync(batchId, UniqueName("طلب قائم"), existingPhone);

        var duplicatePhone = UniquePhone();
        var workbook = BuildWorkbook(
            ("مستورد صحيح", "Valid Import", "ذكر", duplicatePhone),
            ("مكرر داخل الملف", "Duplicate In File", "أنثى", duplicatePhone),
            ("جنس غير صالح", "Invalid Gender", "غير محدد", UniquePhone()),
            ("طلب قائم", "Existing Application", "ذكر", existingPhone));

        using var scope = _fixture.Factory.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<ApplicationsImportService>();

        var model = new RegistrationImportPageViewModel
        {
            CourseId = courseId,
            BatchId = batchId,
            ImportStatus = "Pending",
            File = ToFormFile(workbook)
        };

        var result = await import.PreparePreviewAsync(model, new[] { courseId });

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Model.Preview);
        var preview = result.Model.Preview!;
        Assert.Equal(4, preview.TotalRows);
        Assert.Equal(1, preview.ValidRows);
        Assert.Equal(3, preview.InvalidRows);
        Assert.Contains(preview.Rows, row =>
            row.Errors.Contains("رقم الهاتف مكرر داخل الملف لنفس الدورة"));
        Assert.Contains(preview.Rows, row =>
            row.Errors.Contains("يوجد طلب قائم بهذا الرقم لهذه الدفعة بالفعل"));
        Assert.Contains(preview.Rows, row =>
            row.Errors.Contains("الجنس يجب أن يكون ذكر أو أنثى."));
    }

    [Fact]
    public async Task Import_confirm_consumes_the_token_persists_rows_and_approves_when_requested()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تأكيد خدمة"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.Open, capacity: 10);
        var workbook = BuildWorkbook(
            ("مستورد أول", "First Import", "ذكر", UniquePhone()),
            ("مستورد ثان", "Second Import", "أنثى", UniquePhone()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<ApplicationsImportService>();

        var model = new RegistrationImportPageViewModel
        {
            CourseId = courseId,
            BatchId = batchId,
            ImportStatus = "Accepted",
            File = ToFormFile(workbook)
        };

        var prepared = await import.PreparePreviewAsync(model, new[] { courseId });
        Assert.True(prepared.Succeeded);
        var token = prepared.Model.Preview!.Token;

        var preview = import.TakePreview(token);
        Assert.NotNull(preview);
        Assert.Null(import.TakePreview(token));

        var result = await import.ConfirmAsync(preview!, "test-admin", new[] { courseId });

        Assert.Equal(ImportConfirmStatus.Completed, result.Status);
        Assert.Equal(2, result.Created);
        Assert.Equal(2, result.Approved);

        var stored = await _fixture.Factory.WithDbAsync(async db => new
        {
            Applications = await db.Applications.AsNoTracking()
                .Where(a => a.BatchId == batchId)
                .ToListAsync(),
            Invoices = await db.Invoices.AsNoTracking()
                .CountAsync(i => i.Registration!.BatchId == batchId)
        });

        Assert.Equal(2, stored.Applications.Count);
        Assert.All(stored.Applications, application =>
        {
            Assert.Equal(ApplicationStages.Approved, application.Stage);
            Assert.NotNull(application.EnrollmentId);
        });
        Assert.Equal(2, stored.Invoices);
    }

    [Fact]
    public async Task Import_confirm_rejects_a_token_outside_the_course_scope()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة نطاق استيراد"));
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة خارج النطاق"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.Open, capacity: 10);
        var workbook = BuildWorkbook(("مستورد نطاق", "Scoped Import", "ذكر", UniquePhone()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<ApplicationsImportService>();

        var prepared = await import.PreparePreviewAsync(new RegistrationImportPageViewModel
        {
            CourseId = courseId,
            BatchId = batchId,
            ImportStatus = "Pending",
            File = ToFormFile(workbook)
        }, new[] { courseId });

        var preview = import.TakePreview(prepared.Model.Preview!.Token);
        var result = await import.ConfirmAsync(preview!, "test-admin", new[] { otherCourseId });

        Assert.Equal(ImportConfirmStatus.CourseForbidden, result.Status);
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db =>
            db.Applications.CountAsync(a => a.BatchId == batchId)));
    }

    [Fact]
    public async Task Applications_index_and_export_apply_the_same_course_filter()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تصدير"));
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تصدير أخرى"));
        var batchId = await CreateBatchAsync(courseId, BatchStatuses.Open, capacity: 10);
        var otherBatchId = await CreateBatchAsync(otherCourseId, BatchStatuses.Open, capacity: 10);
        var visible = await SubmitAsync(batchId, UniqueName("ظاهر في التصدير"));
        var hidden = await SubmitAsync(otherBatchId, UniqueName("مخفي عن التصدير"));

        var admin = await SignInAdminAsync();
        var html = WebUtility.HtmlDecode(
            await admin.GetStringAsync($"/Applications?courseId={courseId}"));

        Assert.Contains(visible.ApplicationNumber, html);
        Assert.DoesNotContain(hidden.ApplicationNumber, html);

        var export = await admin.GetAsync($"/Applications/ExportXlsx?courseId={courseId}");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);

        await using var stream = await export.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(stream);
        var values = workbook.Worksheets.First().CellsUsed()
            .Select(cell => cell.GetString())
            .ToList();

        Assert.Contains(values, value => value == visible.ApplicationNumber);
        Assert.DoesNotContain(values, value => value == hidden.ApplicationNumber);
    }

    private async Task<Application> SubmitAsync(int batchId, string name, string? phone = null)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        return await workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = batchId,
            BypassRegistrationWindow = true,
            Source = ApplicationSources.Staff,
            CreatedBy = "test-admin",
            Profile = new StudentProfile
            {
                FullNameArabic = name,
                FullNameEnglish = "Service Student",
                Gender = "Male",
                Phone = phone ?? UniquePhone()
            }
        });
    }

    private Task<int> CreateBatchAsync(int courseId, string status, int capacity) =>
        _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"SVC-{Guid.NewGuid():N}"[..12],
                Name = "دفعة خدمات",
                Capacity = capacity,
                Status = status,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                RegistrationOpenFrom = DateTime.Today.AddDays(-1),
                RegistrationOpenTo = DateTime.Today.AddDays(30),
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

    private static byte[] BuildWorkbook(
        params (string Arabic, string English, string Gender, string Phone)[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Data");
        string[] headers = { "الاسم بالعربية", "الاسم بالإنجليزية", "الجنس", "الهاتف" };
        for (var i = 0; i < headers.Length; i++)
            sheet.Cell(1, i + 1).Value = headers[i];

        var row = 2;
        foreach (var item in rows)
        {
            sheet.Cell(row, 1).Value = item.Arabic;
            sheet.Cell(row, 2).Value = item.English;
            sheet.Cell(row, 3).Value = item.Gender;
            sheet.Cell(row, 4).Value = item.Phone;
            row++;
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static IFormFile ToFormFile(byte[] content) =>
        new FormFile(new MemoryStream(content), 0, content.Length, "File", "applications.xlsx");

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));
        return client;
    }

    private static string UniquePhone() => $"+9677{Random.Shared.Next(10000000, 99999999)}";

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 30)];
}
