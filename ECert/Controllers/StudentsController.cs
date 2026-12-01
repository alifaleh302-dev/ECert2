using ECert.Data;
using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>The student directory: one card per person with every application and enrollment.</summary>
[Authorize]
public class StudentsController : Controller
{
    private readonly ECertDbContext _db;
    private readonly StudentMergeService _merge;
    private readonly AuditLogService _audit;

    public StudentsController(ECertDbContext db, StudentMergeService merge, AuditLogService audit)
    {
        _db = db;
        _merge = merge;
        _audit = audit;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(AdminPermissions.ManageStudents, AdminPermissions.ViewStudents);
    private bool CanManage => HasPermission(AdminPermissions.ManageStudents);

    public async Task<IActionResult> Index(string? search, int page = 1)
    {
        if (!CanView) return Forbid();

        const int pageSize = 30;
        var query = _db.Students.Where(s => s.Status != StudentStatuses.Merged);

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(s =>
                s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
                s.Applications.Any(a => allowed.Contains(a.CourseId)));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(s =>
                s.StudentNumber.Contains(term) ||
                s.FullName.Contains(term) ||
                s.Phone.Contains(term) ||
                (s.Email != null && s.Email.Contains(term)));
        }

        var total = await query.CountAsync();
        var students = await query
            .OrderByDescending(s => s.CreatedAt)
            .Skip(Math.Max(0, page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new StudentListRow
            {
                StudentId = s.StudentId,
                StudentNumber = s.StudentNumber,
                FullName = s.FullName,
                Phone = s.Phone,
                Email = s.Email,
                Status = s.Status,
                CreatedAt = s.CreatedAt,
                EnrollmentCount = s.Enrollments.Count,
                ActiveCount = s.Enrollments.Count(r =>
                    r.Status == EnrollmentStatuses.PendingPayment ||
                    r.Status == EnrollmentStatuses.Accepted)
            })
            .ToListAsync();

        ViewBag.Search = search;
        ViewBag.Page = page;
        ViewBag.PageSize = pageSize;
        ViewBag.Total = total;
        ViewBag.CanManage = CanManage;
        return View(students);
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanView) return Forbid();

        var student = await _db.Students
            .Include(s => s.MergedInto)
            .Include(s => s.University)
            .Include(s => s.College)
            .Include(s => s.AcademicSpecialization)
            .Include(s => s.Enrollments).ThenInclude(r => r.Course)
            .Include(s => s.Enrollments).ThenInclude(r => r.Batch)
            .Include(s => s.Enrollments).ThenInclude(r => r.Invoice)
            .Include(s => s.Enrollments).ThenInclude(r => r.Certificate)
            .Include(s => s.Applications).ThenInclude(a => a.Batch)
            .Include(s => s.Applications).ThenInclude(a => a.Course)
            .FirstOrDefaultAsync(s => s.StudentId == id);

        if (student == null) return NotFound();

        // Course-confined staff see the student only when they share at least one course.
        if (User.AllowedCourseIds() is { } allowed &&
            !student.Enrollments.Any(r => allowed.Contains(r.CourseId)) &&
            !student.Applications.Any(a => allowed.Contains(a.CourseId)))
            return Forbid();

        ViewBag.CanManage = CanManage;
        ViewBag.MergedDuplicates = await _db.Students.AsNoTracking()
            .Where(s => s.MergedIntoStudentId == id)
            .OrderBy(s => s.StudentNumber)
            .ToListAsync();
        return View(student);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        if (!CanManage) return Forbid();

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == id);
        if (student == null) return NotFound();
        if (student.Status == StudentStatuses.Merged)
        {
            TempData["Error"] = "هذا الملف مدموج في هوية أخرى ولا يمكن تعديله.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(id, allowed))
            return Forbid();

        return View(student);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, string fullName, string phone, string? email, string? notes)
    {
        if (!CanManage) return Forbid();

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == id);
        if (student == null) return NotFound();
        if (student.Status == StudentStatuses.Merged)
        {
            TempData["Error"] = "هذا الملف مدموج في هوية أخرى ولا يمكن تعديله.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(id, allowed))
            return Forbid();

        var normalized = PhoneNumbers.Normalize(phone);
        if (normalized == null)
        {
            TempData["Error"] = "رقم الهاتف غير صالح.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        if (await _db.Students.AnyAsync(s => s.Phone == normalized && s.StudentId != id))
        {
            TempData["Error"] = "رقم الهاتف مسجل لطالب آخر.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        if (string.IsNullOrWhiteSpace(fullName))
        {
            TempData["Error"] = "اسم الطالب مطلوب.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        student.FullName = fullName.Trim();
        student.FullNameArabic = fullName.Trim();
        student.Phone = normalized;
        student.Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        student.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        student.UpdatedAt = DateTime.Now;

        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "Student", student.StudentId, null, student.FullName);

        TempData["Success"] = "تم تحديث بيانات الطالب.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Merge(int id, string? search)
    {
        if (!CanManage) return Forbid();

        var student = await _db.Students.AsNoTracking()
            .Include(s => s.MergedInto)
            .FirstOrDefaultAsync(s => s.StudentId == id);
        if (student == null) return NotFound();
        if (student.Status == StudentStatuses.Merged || student.MergedIntoStudentId != null)
        {
            TempData["Error"] = "هذا الملف مدموج بالفعل.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var allowed = User.AllowedCourseIds();
        if (allowed != null && !await StudentWithinCoursesAsync(id, allowed)) return Forbid();

        var query = _db.Students.AsNoTracking()
            .Where(s => s.StudentId != id && s.Status != StudentStatuses.Merged);

        if (allowed != null)
        {
            query = query.Where(s =>
                s.Enrollments.All(r => allowed.Contains(r.CourseId)) &&
                s.Applications.All(a => allowed.Contains(a.CourseId)));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(s =>
                s.StudentNumber.Contains(term) ||
                s.FullName.Contains(term) ||
                s.Phone.Contains(term) ||
                (s.Email != null && s.Email.Contains(term)));
        }

        ViewBag.Search = search;
        ViewBag.Candidates = await query
            .OrderByDescending(s => s.CreatedAt)
            .Take(50)
            .ToListAsync();
        return View(student);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Merge(int id, int targetStudentId, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        if (targetStudentId <= 0)
        {
            TempData["Error"] = "اختر الهوية الأساسية التي ستُدمج فيها البيانات.";
            return RedirectToAction(nameof(Merge), new { id });
        }

        var source = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == id);
        var target = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == targetStudentId);
        if (source == null || target == null) return NotFound();

        var allowed = User.AllowedCourseIds();
        if (allowed != null &&
            (!await StudentWithinCoursesAsync(id, allowed) ||
             !await StudentWithinCoursesAsync(targetStudentId, allowed)))
            return Forbid();

        try
        {
            var result = await _merge.MergeAsync(id, targetStudentId, User.Identity?.Name ?? "admin");
            TempData["Success"] =
                $"تم دمج {source.StudentNumber} في {target.StudentNumber}: " +
                $"{result.MovedEnrollments} قيد و{result.MovedApplications} طلب.";
            return RedirectToAction(nameof(Details), new { id = targetStudentId });
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Merge), new { id });
        }
    }

    private async Task<bool> StudentWithinCoursesAsync(int studentId, IReadOnlyCollection<int> allowed) =>
        await _db.Registrations.Where(r => r.StudentId == studentId)
            .AllAsync(r => allowed.Contains(r.CourseId)) &&
        await _db.Applications.Where(a => a.StudentId == studentId)
            .AllAsync(a => allowed.Contains(a.CourseId));

    private async Task<bool> StudentTouchesCoursesAsync(int studentId, IReadOnlyCollection<int> allowed) =>
        await _db.Registrations.AnyAsync(r => r.StudentId == studentId && allowed.Contains(r.CourseId)) ||
        await _db.Applications.AnyAsync(a => a.StudentId == studentId && allowed.Contains(a.CourseId));

    public sealed class StudentListRow
    {
        public int StudentId { get; set; }
        public string StudentNumber { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string Status { get; set; } = StudentStatuses.Active;
        public DateTime CreatedAt { get; set; }
        public int EnrollmentCount { get; set; }
        public int ActiveCount { get; set; }
    }
}
