using System.Net;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the consolidation of the old «التسجيلات» tab into «طلبات الالتحاق»: the redirect,
/// the removed navigation, bulk decisions, manual intake, Excel import/export, and the financial
/// adjustments that now live on invoice details.
/// </summary>
[Collection(AppCollection.Name)]
public class AdminApplicationsConsolidationTests
{
    private static readonly Regex PreviewTokenPattern =
        new("name=\"token\" value=\"([^\"]+)\"", RegexOptions.Compiled);

    private readonly AppFixture _fixture;

    public AdminApplicationsConsolidationTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Old_registrations_routes_permanently_redirect_to_applications()
    {
        var admin = await SignInAdminAsync();

        var root = await admin.GetAsync("/Registrations");
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Equal("/Applications", root.RequestMessage!.RequestUri!.AbsolutePath);

        var nested = await admin.GetAsync("/Registrations/Details/123");
        Assert.Equal(HttpStatusCode.OK, nested.StatusCode);
        Assert.Equal("/Applications", nested.RequestMessage!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Admin_navigation_no_longer_exposes_the_registrations_tab()
    {
        var admin = await SignInAdminAsync();
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Dashboard"));

        Assert.DoesNotContain("التسجيلات", html);
        Assert.Contains("طلبات الالتحاق", html);
    }

    [Fact]
    public async Task Applications_index_exposes_bulk_manual_import_and_export_actions()
    {
        var admin = await SignInAdminAsync();
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Applications"));

        Assert.Contains("/Applications/Create", html);
        Assert.Contains("/Applications/Import", html);
        Assert.Contains("/Applications/ExportXlsx", html);
        Assert.Contains("قبول المحدد", html);
        Assert.Contains("رفض المحدد", html);
        Assert.DoesNotContain("التسجيلات", html);
    }

    [Fact]
    public async Task Bulk_approve_creates_enrollments_and_invoices_and_respects_capacity()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة قبول جماعي"));
        var batchId = await CreateBatchAsync(courseId, capacity: 1, status: BatchStatuses.Open);
        var first = await SubmitApplicationAsync(batchId, UniqueName("مقبول أول"));
        var second = await SubmitApplicationAsync(batchId, UniqueName("مقبول ثان"));
        var admin = await SignInAdminAsync();
        var token = await admin.FetchTokenAsync("/Applications");

        var response = await admin.PostFormWithTokenAsync(token, "/Applications/BulkAction", new[]
        {
            new KeyValuePair<string, string>("action", "approve"),
            new KeyValuePair<string, string>("returnUrl", "/Applications"),
            new KeyValuePair<string, string>("ids", first.ApplicationId.ToString()),
            new KeyValuePair<string, string>("ids", second.ApplicationId.ToString())
        });
        response.EnsureSuccessStatusCode();

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            First = await db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == first.ApplicationId),
            Second = await db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == second.ApplicationId),
            EnrollmentCount = await db.Registrations.CountAsync(r => r.BatchId == batchId),
            InvoiceCount = await db.Invoices.CountAsync(i => i.Registration!.BatchId == batchId)
        });

        Assert.Equal(ApplicationStages.Approved, result.First.Stage);
        Assert.NotNull(result.First.EnrollmentId);
        Assert.Equal(ApplicationStages.Waitlisted, result.Second.Stage);
        Assert.Null(result.Second.EnrollmentId);
        Assert.Equal(1, result.EnrollmentCount);
        Assert.Equal(1, result.InvoiceCount);
    }

    [Fact]
    public async Task Bulk_reject_records_a_reason_for_every_selected_application()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة رفض جماعي"));
        var batchId = await CreateBatchAsync(courseId, capacity: 5, status: BatchStatuses.Open);
        var first = await SubmitApplicationAsync(batchId, UniqueName("مرفوض أول"));
        var second = await SubmitApplicationAsync(batchId, UniqueName("مرفوض ثان"));
        var admin = await SignInAdminAsync();
        var token = await admin.FetchTokenAsync("/Applications");

        var response = await admin.PostFormWithTokenAsync(token, "/Applications/BulkAction", new[]
        {
            new KeyValuePair<string, string>("action", "reject"),
            new KeyValuePair<string, string>("note", "بيانات غير مكتملة"),
            new KeyValuePair<string, string>("returnUrl", "/Applications"),
            new KeyValuePair<string, string>("ids", first.ApplicationId.ToString()),
            new KeyValuePair<string, string>("ids", second.ApplicationId.ToString())
        });
        response.EnsureSuccessStatusCode();

        var rejected = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking()
                .Where(a => a.ApplicationId == first.ApplicationId || a.ApplicationId == second.ApplicationId)
                .ToListAsync());

        Assert.All(rejected, application =>
        {
            Assert.Equal(ApplicationStages.Rejected, application.Stage);
            Assert.Equal("بيانات غير مكتملة", application.RejectionReason);
        });
    }

    [Fact]
    public async Task Manual_add_creates_student_application_registration_and_invoice()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة إضافة يدوية"));
        var batchId = await CreateBatchAsync(courseId, capacity: 5, status: BatchStatuses.Open);
        var admin = await SignInAdminAsync();
        var name = UniqueName("متدرب يدوي");
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";

        var response = await admin.PostFormAsync("/Applications/Create", "/Applications/Create", new Dictionary<string, string>
        {
            ["FullNameArabic"] = name,
            ["FullNameEnglish"] = "Manual Trainee",
            ["Phone"] = phone,
            ["Gender"] = "Male",
            ["CourseId"] = courseId.ToString(),
            ["BatchId"] = batchId.ToString(),
            ["AcceptImmediately"] = "true"
        });
        response.EnsureSuccessStatusCode();

        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
                .SingleAsync(a => a.SubmittedFullNameArabic == name));

        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.NotNull(application.EnrollmentId);
        Assert.NotNull(application.Enrollment);
        Assert.Equal(application.StudentId, application.Enrollment!.StudentId);
        Assert.Equal(batchId, application.Enrollment.BatchId);
        Assert.NotNull(application.Enrollment.Invoice);
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == phone)));
    }

    [Fact]
    public async Task Import_preview_and_confirm_create_students_and_applications_and_accepted_import_creates_invoices()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة استيراد"));
        var batchId = await CreateBatchAsync(courseId, capacity: 10, status: BatchStatuses.Open);
        var admin = await SignInAdminAsync();

        var pendingPhone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var pendingName = UniqueName("مستورد معلق");
        await RunImportAsync(admin, courseId, batchId, "Pending",
            (pendingName, "Imported Pending", "ذكر", pendingPhone));

        var pendingApplication = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.SubmittedPhone == pendingPhone));
        Assert.Equal(ApplicationStages.UnderReview, pendingApplication.Stage);
        Assert.Null(pendingApplication.EnrollmentId);
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == pendingPhone)));

        var acceptedPhone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var acceptedName = UniqueName("مستورد مقبول");
        await RunImportAsync(admin, courseId, batchId, "Accepted",
            (acceptedName, "Imported Accepted", "أنثى", acceptedPhone));

        var acceptedApplication = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.SubmittedPhone == acceptedPhone));
        Assert.Equal(ApplicationStages.Approved, acceptedApplication.Stage);
        Assert.NotNull(acceptedApplication.EnrollmentId);
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.CountAsync(i => i.RegistrationId == acceptedApplication.EnrollmentId)));
    }

    [Fact]
    public async Task Invoice_details_exposes_financial_adjustments_and_requests_an_exemption_without_changing_totals()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة إعفاء"));
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await TestAppFactory.EnsureBatchAsync(db, courseId);
            batch.ExemptionCapAmount = 500m;
            batch.ExemptionCapUpdatedBy = "test";
            batch.ExemptionCapUpdatedAt = DateTime.Now;
            db.CourseFees.Add(new CourseFee
            {
                BatchId = batch.BatchId,
                Name = "رسوم الشهادة",
                FeeType = CourseFeeTypes.Certificate,
                Amount = 100m,
                IsActive = true,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var seed = await _fixture.Factory.SeedPortalStudentAsync(
            phone, courseId: courseId, invoiceTotal: 500m, invoicePaid: 0m,
            status: EnrollmentStatuses.Accepted);

        var admin = await SignInAdminAsync();
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Invoices/Details/{seed.InvoiceId}"));
        Assert.Contains("الإعفاء المالي", html);
        Assert.Contains("RequestExemption", html);
        Assert.Contains("رسوم الشهادة", html);
        Assert.Contains("ActivateCertificateFee", html);

        var token = await admin.FetchTokenAsync($"/Invoices/Details/{seed.InvoiceId}");
        var response = await admin.PostFormWithTokenAsync(token, "/Invoices/RequestExemption", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", seed.InvoiceId.ToString()),
            new KeyValuePair<string, string>("RegistrationId", seed.RegistrationId.ToString()),
            new KeyValuePair<string, string>("ExemptionAmount", "100"),
            new KeyValuePair<string, string>("Reason", "منحة")
        });
        response.EnsureSuccessStatusCode();

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Registration = await db.Registrations.AsNoTracking()
                .SingleAsync(r => r.RegistrationId == seed.RegistrationId),
            Invoice = await db.Invoices.AsNoTracking()
                .SingleAsync(i => i.InvoiceId == seed.InvoiceId),
            Request = await db.ExemptionRequests.AsNoTracking()
                .SingleAsync(r => r.InvoiceId == seed.InvoiceId)
        });

        Assert.Equal(0m, result.Registration.ExemptionAmount);
        Assert.Null(result.Registration.ExemptionReason);
        Assert.Equal(0m, result.Invoice.ExemptionAmount);
        Assert.Equal(500m, result.Invoice.TotalAmount);
        Assert.Equal(500m, result.Invoice.RemainingAmount);
        Assert.Equal(ExemptionRequestStatuses.Pending, result.Request.Status);
        Assert.Equal(100m, result.Request.Amount);
        Assert.Equal("منحة", result.Request.Reason);
    }

    [Fact]
    public async Task Application_details_show_the_invoice_and_post_admission_actions()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تفاصيل"));
        var currentBatchId = await CreateBatchAsync(courseId, capacity: 5, status: BatchStatuses.InProgress);
        await CreateBatchAsync(courseId, capacity: 5, status: BatchStatuses.Open);
        var application = await SubmitApplicationAsync(currentBatchId, UniqueName("طالب تفاصيل"));

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            await workflow.ApproveAsync(application.ApplicationId, "test-admin");
        }

        var stored = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
                .SingleAsync(a => a.ApplicationId == application.ApplicationId));

        Assert.NotNull(stored.Enrollment?.Invoice);
        var invoiceId = stored.Enrollment!.Invoice!.InvoiceId;

        var admin = await SignInAdminAsync();
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Applications/Details/{application.ApplicationId}"));

        Assert.Contains($"/Invoices/Details/{invoiceId}", html);
        Assert.Contains("انسحاب القيد", html);
        Assert.Contains("نقل إلى دفعة", html);
        Assert.Contains("إغلاق الدفعة", html);
    }

    [Fact]
    public async Task Archive_restore_and_permanent_delete_routes_are_gone()
    {
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone);
        var admin = await SignInAdminAsync();

        var archive = await admin.GetAsync($"/Registrations/Archive/{seed.RegistrationId}");
        Assert.Equal("/Applications", archive.RequestMessage!.RequestUri!.AbsolutePath);

        var delete = await admin.PostFormAsync("/Applications", $"/Registrations/Delete/{seed.RegistrationId}",
            Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal("/Applications", delete.RequestMessage!.RequestUri!.AbsolutePath);

        var status = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking()
                .Where(r => r.RegistrationId == seed.RegistrationId)
                .Select(r => r.Status)
                .SingleAsync());
        Assert.Equal(EnrollmentStatuses.Accepted, status);

        var missingAction = await admin.GetAsync("/Applications/Archive/1");
        Assert.Equal(HttpStatusCode.NotFound, missingAction.StatusCode);
    }

    private async Task RunImportAsync(
        AppClient admin, int courseId, int batchId, string importStatus,
        params (string Arabic, string English, string Gender, string Phone)[] rows)
    {
        var workbook = BuildImportWorkbook(rows);
        var preview = await admin.PostMultipartAsync(
            "/Applications/Import",
            "/Applications/Import",
            new[]
            {
                new KeyValuePair<string, string>("CourseId", courseId.ToString()),
                new KeyValuePair<string, string>("BatchId", batchId.ToString()),
                new KeyValuePair<string, string>("ImportStatus", importStatus)
            },
            "File", "applications.xlsx", workbook);
        preview.EnsureSuccessStatusCode();

        var previewHtml = await preview.Content.ReadAsStringAsync();
        var match = PreviewTokenPattern.Match(previewHtml);
        Assert.True(match.Success, "the import preview must expose a confirmation token");

        var confirm = await admin.PostFormAsync("/Applications/Import", "/Applications/ConfirmImport", new[]
        {
            new KeyValuePair<string, string>("token", match.Groups[1].Value)
        });
        confirm.EnsureSuccessStatusCode();
    }

    private static byte[] BuildImportWorkbook(
        IEnumerable<(string Arabic, string English, string Gender, string Phone)> rows)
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

    private async Task<Application> SubmitApplicationAsync(int batchId, string name)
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
                FullNameEnglish = "Consolidation Student",
                Gender = "Male",
                Phone = $"+9677{Random.Shared.Next(10000000, 99999999)}"
            }
        });
    }

    private Task<int> CreateBatchAsync(int courseId, int capacity, string status) =>
        _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اختبار",
                Capacity = capacity,
                Status = status,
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

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 30)];
}
