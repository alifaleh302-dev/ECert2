using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace ECert.Controllers;

/// <summary>The student directory: one card per person with every application and enrollment.</summary>
[Authorize]
public class StudentsController : Controller
{
    private readonly ECertDbContext _db;
    private readonly StudentMergeService _merge;
    private readonly AuditLogService _audit;
    private readonly NotificationService _notifications;
    private readonly StudentAccountService _accounts;
    private readonly StudentAccountInvitationService _invites;

    public StudentsController(ECertDbContext db, StudentMergeService merge, AuditLogService audit,
        NotificationService notifications, StudentAccountService accounts, StudentAccountInvitationService invites)
    {
        _db = db;
        _merge = merge;
        _audit = audit;
        _notifications = notifications;
        _accounts = accounts;
        _invites = invites;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(AdminPermissions.ManageStudents, AdminPermissions.ViewStudents);
    private bool CanManage => HasPermission(AdminPermissions.ManageStudents);

    public async Task<IActionResult> Index(
        string? search, int page = 1, int pageSize = PagedResult<StudentListRow>.DefaultPageSize)
    {
        if (!CanView) return Forbid();

        var query = _db.Students.AsNoTracking().Where(s => s.Status != StudentStatuses.Merged);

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

        var size = Math.Min(StudentAccountInvitationService.MaxSelection, PagedResult<StudentListRow>.NormalizePageSize(pageSize));
        var total = await query.CountAsync();
        var totalPages = PagedResult<StudentListRow>.TotalPagesFor(total, size);
        var current = PagedResult<StudentListRow>.NormalizePage(page);
        if (totalPages > 0 && current > totalPages) current = totalPages;

        var items = await query
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.StudentId)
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
            .Skip((current - 1) * size)
            .Take(size)
            .ToListAsync();

        var students = new PagedResult<StudentListRow>(items, current, size, total);

        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        ViewBag.CanEnroll = User.HasPermission(AdminPermissions.ManageApplications);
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
        ViewBag.CanEnroll = User.HasPermission(AdminPermissions.ManageApplications);
        ViewBag.MergedDuplicates = await _db.Students.AsNoTracking()
            .Where(s => s.MergedIntoStudentId == id)
            .OrderBy(s => s.StudentNumber)
            .ToListAsync();
        ViewBag.ProfileChangeRequests = await _db.StudentProfileChangeRequests.AsNoTracking()
            .Where(r => r.StudentId == id && r.Status == StudentProfileChangeRequestStatuses.Pending)
            .OrderBy(r => r.RequestedAt)
            .ToListAsync();
        ViewBag.EnrollmentApplicationIds = student.Applications
            .Where(a => a.EnrollmentId.HasValue)
            .GroupBy(a => a.EnrollmentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.SubmittedAt).First().ApplicationId);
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

        await PopulateStudentEditOptionsAsync();
        return View(student);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, string? fullName, string? fullNameArabic,
        string? fullNameEnglish, string phone, string? email, string? gender,
        int? universityId, int? collegeId, int? academicSpecializationId, string? academicLevel,
        string? notes)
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

        if (await _db.Students.AnyAsync(s =>
                s.Phone == normalized &&
                s.StudentId != id &&
                s.Status != StudentStatuses.Merged))
        {
            TempData["Error"] = "رقم الهاتف مسجل لطالب آخر.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        var normalizedEmail = StudentDirectoryService.NormalizeEmail(email);
        if (normalizedEmail is not null &&
            await _db.Students.AnyAsync(s =>
                s.Email != null &&
                s.Email.Trim().ToLower() == normalizedEmail &&
                s.StudentId != id &&
                s.Status != StudentStatuses.Merged))
        {
            TempData["Error"] = "البريد الإلكتروني مسجل لطالب آخر.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        var arabic = string.IsNullOrWhiteSpace(fullNameArabic) ? fullName?.Trim() : fullNameArabic.Trim();
        if (string.IsNullOrWhiteSpace(arabic))
        {
            TempData["Error"] = "اسم الطالب مطلوب.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        if (gender is not (null or "Male" or "Female"))
        {
            TempData["Error"] = "قيمة الجنس غير صالحة.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        University? university = null;
        College? college = null;
        AcademicSpecialization? specialization = null;
        var level = academicLevel?.Trim();
        var hasAcademic = universityId.HasValue || collegeId.HasValue ||
                          academicSpecializationId.HasValue || !string.IsNullOrWhiteSpace(level);
        if (hasAcademic)
        {
            if (!universityId.HasValue || !collegeId.HasValue ||
                !academicSpecializationId.HasValue || string.IsNullOrWhiteSpace(level))
            {
                TempData["Error"] = "أكمل البيانات الجامعية: الجامعة والكلية والتخصص والمستوى.";
                return RedirectToAction(nameof(Edit), new { id });
            }

            university = await _db.Universities.FirstOrDefaultAsync(u => u.UniversityId == universityId);
            college = await _db.Colleges.FirstOrDefaultAsync(c => c.CollegeId == collegeId);
            specialization = await _db.AcademicSpecializations
                .FirstOrDefaultAsync(s => s.AcademicSpecializationId == academicSpecializationId);
            if (university == null || college == null || specialization == null ||
                college.UniversityId != university.UniversityId ||
                specialization.CollegeId != college.CollegeId ||
                !await _db.AcademicLevelOptions.AnyAsync(l =>
                    l.AcademicSpecializationId == specialization.AcademicSpecializationId &&
                    l.LevelName == level))
            {
                TempData["Error"] = "البيانات الجامعية غير متسلسلة بشكل صحيح.";
                return RedirectToAction(nameof(Edit), new { id });
            }
        }

        student.FullName = arabic;
        student.FullNameArabic = arabic;
        student.FullNameEnglish = string.IsNullOrWhiteSpace(fullNameEnglish) ? null : fullNameEnglish.Trim();
        if (!string.Equals(student.Phone, normalized, StringComparison.Ordinal))
            student.PhoneVerifiedAt = null;
        if (!string.Equals(StudentDirectoryService.NormalizeEmail(student.Email), normalizedEmail, StringComparison.Ordinal))
            student.EmailVerifiedAt = null;
        student.Phone = normalized;
        student.Email = normalizedEmail;
        student.Gender = gender;
        student.UniversityId = university?.UniversityId;
        student.UniversityNameSnapshot = university?.UniversityName;
        student.CollegeId = college?.CollegeId;
        student.CollegeNameSnapshot = college?.CollegeName;
        student.AcademicSpecializationId = specialization?.AcademicSpecializationId;
        student.SpecializationNameSnapshot = specialization?.SpecializationName;
        student.AcademicLevel = hasAcademic ? level : null;
        student.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        student.UpdatedAt = DateTime.Now;

        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "Student", student.StudentId, null, student.FullName);

        TempData["Success"] = "تم تحديث بيانات الطالب.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task PopulateStudentEditOptionsAsync()
    {
        ViewBag.Universities = await _db.Universities.AsNoTracking()
            .OrderByDescending(u => u.IsActive).ThenBy(u => u.UniversityName).ToListAsync();
        ViewBag.Colleges = await _db.Colleges.AsNoTracking()
            .OrderByDescending(c => c.IsActive).ThenBy(c => c.CollegeName).ToListAsync();
        ViewBag.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .OrderByDescending(s => s.IsActive).ThenBy(s => s.SpecializationName).ToListAsync();
        ViewBag.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .OrderByDescending(l => l.IsActive).ThenBy(l => l.SortOrder).ThenBy(l => l.LevelName).ToListAsync();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyAccount(int id)
    {
        if (!CanManage) return Forbid();

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == id);
        if (student == null) return NotFound();
        if (student.Status == StudentStatuses.Merged)
        {
            TempData["Error"] = "هذا الملف مدموج في هوية أخرى ولا يمكن توثيقه.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(id, allowed))
            return Forbid();

        var now = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(student.Phone))
            student.PhoneVerifiedAt ??= now;
        if (!string.IsNullOrWhiteSpace(student.Email))
            student.EmailVerifiedAt ??= now;
        student.UpdatedAt = now;

        await _db.SaveChangesAsync();
        await _notifications.ReleaseAwaitingVerificationAsync(student.StudentId);
        await _audit.LogAsync(User.Identity?.Name ?? "", "VerifyAccount", "Student", student.StudentId,
            null, "Contact channel marked verified by staff");

        TempData["Success"] = student.HasPassword()
            ? "تم توثيق جهة الاتصال؛ الحساب موثّق لأن كلمة المرور مفعّلة."
            : "تم توثيق جهة الاتصال. يبقى الحساب غير موثّق حتى يضبط الطالب كلمة المرور.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DisableAccount(int id, string? reason)
    {
        if (!CanManage) return Forbid();

        if (!await _db.Students.AnyAsync(s => s.StudentId == id)) return NotFound();
        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(id, allowed))
            return Forbid();

        var result = await _accounts.DisableAsync(id, User.Identity?.Name ?? string.Empty, reason);
        switch (result.Status)
        {
            case StudentAccountChangeStatus.Disabled:
                TempData["Success"] =
                    "تم تعطيل حساب الطالب وإلغاء جلساته وأجهزته. لن يستطيع الدخول حتى يُعاد تفعيله.";
                break;
            case StudentAccountChangeStatus.AlreadyDisabled:
                TempData["Info"] = "حساب الطالب معطّل بالفعل.";
                break;
            case StudentAccountChangeStatus.Merged:
                TempData["Error"] = "هذا الملف مدموج في هوية أخرى ولا يمكن تعطيله.";
                break;
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EnableAccount(int id)
    {
        if (!CanManage) return Forbid();

        if (!await _db.Students.AnyAsync(s => s.StudentId == id)) return NotFound();
        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(id, allowed))
            return Forbid();

        var result = await _accounts.EnableAsync(id, User.Identity?.Name ?? string.Empty);
        switch (result.Status)
        {
            case StudentAccountChangeStatus.Enabled:
                TempData["Success"] = "تم إعادة تفعيل حساب الطالب. يمكنه تسجيل الدخول من جديد.";
                break;
            case StudentAccountChangeStatus.AlreadyEnabled:
                TempData["Info"] = "حساب الطالب نشط بالفعل.";
                break;
            case StudentAccountChangeStatus.Merged:
                TempData["Error"] = "هذا الملف مدموج في هوية أخرى ولا يمكن تفعيله.";
                break;
        }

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

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveProfileChange(int id, string? note)
    {
        if (!CanManage) return Forbid();

        var request = await _db.StudentProfileChangeRequests
            .FirstOrDefaultAsync(r => r.StudentProfileChangeRequestId == id);
        if (request == null) return NotFound();

        if (request.Status != StudentProfileChangeRequestStatuses.Pending)
        {
            TempData["Error"] = "تمت معالجة هذا الطلب مسبقًا.";
            return RedirectToAction(nameof(Details), new { id = request.StudentId });
        }

        if (User.AllowedCourseIds() is { } allowed &&
            !await StudentTouchesCoursesAsync(request.StudentId, allowed))
            return Forbid();

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == request.StudentId);
        if (student == null) return NotFound();

        if (request.Kind == StudentProfileChangeRequestKinds.Name)
        {
            var arabic = string.IsNullOrWhiteSpace(request.RequestedFullNameArabic)
                ? null
                : request.RequestedFullNameArabic.Trim();
            var english = string.IsNullOrWhiteSpace(request.RequestedFullNameEnglish)
                ? null
                : request.RequestedFullNameEnglish.Trim();

            if (arabic == null && english == null)
            {
                TempData["Error"] = "لا يوجد اسم مطلوب في هذا الطلب.";
                return RedirectToAction(nameof(Details), new { id = request.StudentId });
            }

            if (arabic != null)
            {
                student.FullNameArabic = arabic;
                student.FullName = arabic;
            }
            if (english != null)
            {
                student.FullNameEnglish = english;
            }
            student.UpdatedAt = DateTime.Now;
        }
        else if (request.Kind == StudentProfileChangeRequestKinds.Profile)
        {
            var arabic = string.IsNullOrWhiteSpace(request.RequestedFullNameArabic)
                ? student.FullNameArabic
                : request.RequestedFullNameArabic.Trim();
            var english = string.IsNullOrWhiteSpace(request.RequestedFullNameEnglish)
                ? student.FullNameEnglish
                : request.RequestedFullNameEnglish.Trim();
            var gender = string.IsNullOrWhiteSpace(request.RequestedGender)
                ? student.Gender
                : request.RequestedGender.Trim();

            if (gender is not (null or "Male" or "Female"))
            {
                TempData["Error"] = "قيمة الجنس في الطلب غير صالحة.";
                return RedirectToAction(nameof(Details), new { id = request.StudentId });
            }

            if (!string.IsNullOrWhiteSpace(arabic))
            {
                student.FullNameArabic = arabic;
                student.FullName = arabic;
            }
            if (!string.IsNullOrWhiteSpace(english))
                student.FullNameEnglish = english;
            student.Gender = gender;

            student.UniversityId = request.RequestedUniversityId;
            student.UniversityNameSnapshot = request.RequestedUniversityName;
            student.CollegeId = request.RequestedCollegeId;
            student.CollegeNameSnapshot = request.RequestedCollegeName;
            student.AcademicSpecializationId = request.RequestedAcademicSpecializationId;
            student.SpecializationNameSnapshot = request.RequestedSpecializationName;
            student.AcademicLevel = request.RequestedAcademicLevel;
            student.UpdatedAt = DateTime.Now;
        }
        else if (request.Kind == StudentProfileChangeRequestKinds.Phone)
        {
            var normalized = PhoneNumbers.Normalize(request.RequestedPhone);
            if (normalized == null)
            {
                TempData["Error"] = "رقم الهاتف المطلوب غير صالح.";
                return RedirectToAction(nameof(Details), new { id = request.StudentId });
            }

            var duplicate = await _db.Students.AnyAsync(s =>
                s.Phone == normalized &&
                s.StudentId != student.StudentId &&
                s.Status != StudentStatuses.Merged);
            if (duplicate)
            {
                TempData["Error"] = "رقم الهاتف مسجل لطالب آخر.";
                return RedirectToAction(nameof(Details), new { id = request.StudentId });
            }

            student.Phone = normalized;
            student.PhoneVerifiedAt = DateTime.Now;
            student.UpdatedAt = DateTime.Now;
        }
        else
        {
            TempData["Error"] = "نوع الطلب غير معروف.";
            return RedirectToAction(nameof(Details), new { id = request.StudentId });
        }

        request.Status = StudentProfileChangeRequestStatuses.Approved;
        request.DecidedAt = DateTime.Now;
        request.DecidedBy = User.Identity?.Name ?? string.Empty;
        request.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "ApproveProfileChange",
            "StudentProfileChangeRequest", request.StudentProfileChangeRequestId, null, student.FullName);

        TempData["Success"] = "تمت الموافقة على طلب تعديل البيانات.";
        return RedirectToAction(nameof(Details), new { id = request.StudentId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectProfileChange(int id, string? note)
    {
        if (!CanManage) return Forbid();

        var request = await _db.StudentProfileChangeRequests
            .FirstOrDefaultAsync(r => r.StudentProfileChangeRequestId == id);
        if (request == null) return NotFound();

        if (request.Status != StudentProfileChangeRequestStatuses.Pending)
        {
            TempData["Error"] = "تمت معالجة هذا الطلب مسبقًا.";
            return RedirectToAction(nameof(Details), new { id = request.StudentId });
        }

        if (User.AllowedCourseIds() is { } allowed &&
            !await StudentTouchesCoursesAsync(request.StudentId, allowed))
            return Forbid();

        request.Status = StudentProfileChangeRequestStatuses.Rejected;
        request.DecidedAt = DateTime.Now;
        request.DecidedBy = User.Identity?.Name ?? string.Empty;
        request.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "RejectProfileChange",
            "StudentProfileChangeRequest", request.StudentProfileChangeRequestId, null, null);

        TempData["Success"] = "تم رفض طلب تعديل البيانات.";
        return RedirectToAction(nameof(Details), new { id = request.StudentId });
    }

    private async Task<bool> StudentWithinCoursesAsync(int studentId, IReadOnlyCollection<int> allowed) =>
        await _db.Registrations.Where(r => r.StudentId == studentId)
            .AllAsync(r => allowed.Contains(r.CourseId)) &&
        await _db.Applications.Where(a => a.StudentId == studentId)
            .AllAsync(a => allowed.Contains(a.CourseId));

    private async Task<bool> StudentTouchesCoursesAsync(int studentId, IReadOnlyCollection<int> allowed) =>
        await _db.Registrations.AnyAsync(r => r.StudentId == studentId && allowed.Contains(r.CourseId)) ||
        await _db.Applications.AnyAsync(a => a.StudentId == studentId && allowed.Contains(a.CourseId));

    public sealed record InviteReviewRequest(int[]? StudentIds, bool Bulk);
    public sealed record InviteSendRequest(string? ReviewToken);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReviewInvitations([FromBody] InviteReviewRequest? request, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!CanManage || string.IsNullOrEmpty(actor)) return Forbid();
        if (!ModelState.IsValid || request?.StudentIds is not { Length: > 0 and <= StudentAccountInvitationService.MaxSelection } ids ||
            ids.Any(id => id <= 0) || (!request.Bulk && ids.Length != 1)) return BadRequest();
        var distinct = ids.Distinct().ToArray();
        var students = await InvitationStudents(distinct).ToDictionaryAsync(s => s.StudentId, ct);
        if (students.Count != distinct.Length) return Forbid();
        var purpose = !request.Bulk && students[distinct[0]].HasPassword()
            ? StudentOtpChallenge.PurposeReset : StudentOtpChallenge.PurposeSetup;
        var review = _invites.Prepare(actor, purpose, distinct.Select(id => students[id]).ToArray());
        Response.Headers.CacheControl = "no-store";
        return Json(new { review.Rows, review.ReviewToken, purpose });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendInvitations([FromBody] InviteSendRequest? request, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!CanManage || string.IsNullOrEmpty(actor)) return Forbid();
        var review = _invites.ReadReview(request?.ReviewToken, actor);
        if (review is null) return BadRequest();
        Response.Headers.CacheControl = "no-store";
        var results = new List<StudentInviteResult>();
        foreach (var target in review.Students)
        {
            ct.ThrowIfCancellationRequested();
            var student = await InvitationStudents([target.Id]).SingleOrDefaultAsync(ct);
            if (student is null)
                results.Add(new(target.Id, "طالب", "لم يُرسل: لم يعد الملف متاحاً ضمن نطاقك"));
            else
                results.Add(await _invites.SendAsync(review, target, student, User.Identity?.Name ?? actor, ct));
        }
        return Json(new { results });
    }

    private IQueryable<Student> InvitationStudents(int[] ids)
    {
        var q = _db.Students.AsNoTracking().Where(s => ids.Contains(s.StudentId) && s.Status != StudentStatuses.Merged && s.MergedIntoStudentId == null);
        if (User.AllowedCourseIds() is { } allowed)
            q = q.Where(s => s.Enrollments.Any(r => allowed.Contains(r.CourseId)) || s.Applications.Any(a => allowed.Contains(a.CourseId)));
        return q;
    }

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
