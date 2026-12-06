using ECert.Models;
using ECert.Services;
using ECert.Services.Excel;
using ECert.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

[Authorize]
public class CoursesManageController : Controller
{
    private readonly CoursesManageQueryService _query;
    private readonly CourseImportService _import;
    private readonly CourseExportService _export;
    private readonly CourseCommandService _commands;

    public CoursesManageController(
        CoursesManageQueryService query,
        CourseImportService import,
        CourseExportService export,
        CourseCommandService commands)
    {
        _query = query;
        _import = import;
        _export = export;
        _commands = commands;
    }

    private bool HasPermission(string perm) => User.HasClaim(c => c.Type == "Permission" && c.Value == perm);

    private async Task LoadCourseFormOptions()
    {
        var options = await _query.GetFormOptionsAsync();
        SetCourseFormOptions(options);
    }

    private void SetCourseFormOptions(CourseFormOptions options)
    {
        ViewBag.Categories = options.Categories;
        ViewBag.Instructors = options.Instructors;
        ViewBag.CertificateDesigns = options.CertificateDesigns;
    }

    private void AddIssues(IReadOnlyList<CourseValidationIssue>? issues)
    {
        if (issues == null) return;

        foreach (var issue in issues)
        {
            if (issue.ReplaceExisting) ModelState.Remove(issue.Field);
            ModelState.AddModelError(issue.Field, issue.Message);
        }
    }

    private static CourseUpload? ToUpload(IFormFile? file) =>
        file is { Length: > 0 }
            ? new CourseUpload(file.FileName, file.Length, file.OpenReadStream)
            : null;

    private static IReadOnlyList<CoursePartnerInput> ToPartnerInputs(IEnumerable<CoursePartnerFormRow> rows) =>
        rows.Select(row => new CoursePartnerInput(
            row.Name, ToUpload(row.Logo), ToUpload(row.Signature), row.RemoveSignature)).ToList();

    public async Task<IActionResult> Index(string? search)
    {
        if (!User.HasAnyPermission(AdminPermissions.ManageCourses, AdminPermissions.ViewCourses)) return Forbid();

        ViewBag.Search = search;
        ViewBag.CanManage = HasPermission(AdminPermissions.ManageCourses);
        var courses = await _query.GetIndexAsync(search, User);
        return View(courses);
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (User.IsCourseRestricted()) return Forbid();
        await LoadCourseFormOptions();
        return View(new Course());
    }

    [HttpGet]
    public async Task<IActionResult> Import()
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (User.IsCourseRestricted()) return Forbid();
        return View(new CourseImportPageViewModel());
    }

    [HttpGet]
    public IActionResult DownloadImportTemplate()
    {
        if (!HasPermission("manage-courses")) return Forbid();

        var file = _import.BuildImportTemplate();
        return File(file.Content, ExcelExport.ContentType, file.FileName);
    }

    [HttpGet]
    public async Task<IActionResult> Export()
    {
        if (!User.HasAnyPermission(AdminPermissions.ManageCourses, AdminPermissions.ViewCourses)) return Forbid();

        var file = await _export.ExportAsync(User);
        return File(file.Content, ExcelExport.ContentType, file.FileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Import(IFormFile? file)
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (User.IsCourseRestricted()) return Forbid();

        var result = await _import.PreparePreviewAsync(ToUpload(file));
        if (result.ErrorMessage is not null)
            ModelState.AddModelError(nameof(CourseImportPageViewModel.File), result.ErrorMessage);

        return View(result.Model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmImport(string token)
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (User.IsCourseRestricted()) return Forbid();

        var preview = _import.TakePreview(token);
        if (preview is null)
        {
            TempData["Error"] = "انتهت صلاحية المعاينة. ارفع الملف مرة أخرى.";
            return RedirectToAction(nameof(Import));
        }

        var result = await _import.ConfirmAsync(preview, User.Identity?.Name ?? "");
        switch (result.Status)
        {
            case CourseImportConfirmStatus.CannotCommit:
                TempData["Error"] = "لا يمكن اعتماد الملف. يجب معالجة جميع الأخطاء أولاً.";
                return RedirectToAction(nameof(Import));
            case CourseImportConfirmStatus.DuplicateNames:
                TempData["Error"] = "توجد دورات بالاسم نفسه في النظام. لم يتم حفظ أي صف لتجنب التكرار.";
                return RedirectToAction(nameof(Import));
            case CourseImportConfirmStatus.Failed:
                TempData["Error"] = "فشل حفظ الاستيراد بالكامل، ولم يتم حفظ أي دورة.";
                return RedirectToAction(nameof(Index));
        }

        TempData["Success"] = $"تم استيراد {result.Imported} دورة بنجاح دون أخطاء جزئية.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Course course, IFormFile? image)
    {
        if (!HasPermission("manage-courses")) return Forbid();

        _commands.Normalize(course);
        AddIssues(await _commands.ValidateInstructorsAsync(course.SelectedInstructorIds));

        if (!ModelState.IsValid)
        {
            await LoadCourseFormOptions();
            return View(course);
        }

        var result = await _commands.CreateAsync(
            course, ToUpload(image), ToPartnerInputs(course.PartnerRows), User.Identity?.Name ?? "");

        if (result.Status == CourseCommandStatus.NotFound) return NotFound();
        if (result.Status == CourseCommandStatus.ValidationFailed)
        {
            AddIssues(result.Issues);
            await LoadCourseFormOptions();
            return View(result.FormModel ?? course);
        }

        TempData["Success"] = "تمت إضافة الدورة بنجاح.";
        return RedirectToAction("Index");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        if (!HasPermission("manage-courses")) return Forbid();

        var model = await _query.GetEditAsync(id, User);
        if (model == null) return NotFound();

        SetCourseFormOptions(model.Options);
        return View(model.Course);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Course course, IFormFile? image)
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (!User.CanAccessCourse(course.CourseId)) return Forbid();

        _commands.Normalize(course);
        AddIssues(await _commands.ValidateInstructorsAsync(course.SelectedInstructorIds));

        if (!ModelState.IsValid)
        {
            await LoadCourseFormOptions();
            return View(course);
        }

        var result = await _commands.UpdateAsync(
            course, ToUpload(image), ToPartnerInputs(course.PartnerRows), User.Identity?.Name ?? "");

        if (result.Status == CourseCommandStatus.NotFound) return NotFound();
        if (result.Status == CourseCommandStatus.ValidationFailed)
        {
            AddIssues(result.Issues);
            await LoadCourseFormOptions();
            return View(result.FormModel ?? course);
        }

        TempData["Success"] = "تم تعديل الدورة بنجاح.";
        return RedirectToAction("Index");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(int id, string status)
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (!User.CanAccessCourse(id)) return Forbid();

        var result = await _commands.ChangeStatusAsync(id, status, User.Identity?.Name ?? "");
        switch (result.Status)
        {
            case CourseStatusChangeStatus.InvalidStatus:
                return BadRequest();
            case CourseStatusChangeStatus.NotFound:
                return NotFound();
            case CourseStatusChangeStatus.NoChange:
                return RedirectToAction("Index");
            case CourseStatusChangeStatus.InvalidTransition:
                TempData["Error"] = result.Message;
                return RedirectToAction("Index");
        }

        TempData["Success"] = "تم تغيير حالة الدورة.";
        return RedirectToAction("Index");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        if (!HasPermission("manage-courses")) return Forbid();
        if (!User.CanAccessCourse(id)) return Forbid();

        if (!await _commands.DeleteAsync(id, User.Identity?.Name ?? "")) return NotFound();

        TempData["Success"] = "تم أرشفة الدورة.";
        return RedirectToAction("Index");
    }
}
