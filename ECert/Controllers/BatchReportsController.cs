using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Services.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

/// <summary>
/// Batch-level reports: a filterable list of intakes and a per-batch drill-down (seats, application
/// funnel, enrollment statuses, invoice totals and the roster) with a CSV export. Read-only; the
/// section is unlocked by the same manage/view-batches permissions that open the batches screen.
/// </summary>
[Authorize]
public class BatchReportsController : Controller
{
    private readonly BatchReportService _reports;

    public BatchReportsController(BatchReportService reports) => _reports = reports;

    private bool CanView => User.CanAccessSection("BatchReports");

    public async Task<IActionResult> Index(int? courseId, string? status, string? search, CancellationToken ct)
    {
        if (!CanView) return Forbid();

        var filter = new BatchReportFilter(courseId, status, search);
        var rows = await _reports.GetListAsync(User, filter, ct);

        ViewBag.Courses = await _reports.GetCoursesAsync(User, ct);
        ViewBag.CourseId = courseId;
        ViewBag.Status = status;
        ViewBag.Search = search;
        return View(rows);
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        if (!CanView) return Forbid();

        var result = await _reports.GetDetailAsync(User, id, ct);
        if (result.Status == BatchReportLookupStatus.NotFound) return NotFound();
        if (result.Status == BatchReportLookupStatus.Forbidden) return Forbid();

        return View(result.Detail!);
    }

    /// <summary>Downloads the batch roster as UTF-8 CSV (with BOM) so Arabic opens correctly in Excel.</summary>
    public async Task<IActionResult> Export(int id, CancellationToken ct)
    {
        if (!CanView) return Forbid();

        var result = await _reports.GetDetailAsync(User, id, ct);
        if (result.Status == BatchReportLookupStatus.NotFound) return NotFound();
        if (result.Status == BatchReportLookupStatus.Forbidden) return Forbid();

        var detail = result.Detail!;
        var fileNameScope = string.Concat(detail.BatchCode.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (string.IsNullOrWhiteSpace(fileNameScope)) fileNameScope = "batch";

        var headers = new[] { "الاسم", "الهاتف", "حالة القيد", "رقم الفاتورة", "حالة الفاتورة", "المدفوع", "المتبقي" };
        var rows = detail.Students.Select(student => new object?[]
        {
            student.Name,
            student.Phone,
            student.RegistrationStatusLabel,
            student.InvoiceNumber ?? "—",
            student.InvoiceStatusLabel,
            student.Paid,
            student.Remaining
        });

        return CsvExport.Build("batch-report", headers, rows, scope: fileNameScope);
    }
}
