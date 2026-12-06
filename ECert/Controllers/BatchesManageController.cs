using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// Batches are the unit of delivery: each one carries its own dates, room, seat cap, registration
/// window and payment policy. The course page stays a catalogue entry and links here.
/// </summary>
[Authorize]
public class BatchesManageController : Controller
{
    private readonly ECertDbContext _db;
    private readonly BatchCapacityService _capacity;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly AuditLogService _audit;
    private readonly CourseCommandService _courses;

    public BatchesManageController(ECertDbContext db, BatchCapacityService capacity,
        EnrollmentWorkflowService workflow, AuditLogService audit, CourseCommandService courses)
    {
        _db = db;
        _capacity = capacity;
        _workflow = workflow;
        _audit = audit;
        _courses = courses;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(AdminPermissions.ManageBatches, AdminPermissions.ViewBatches);
    private bool CanManage => HasPermission(AdminPermissions.ManageBatches);

    public async Task<IActionResult> Index(
        int? courseId, string? status, string? search,
        int page = 1, int pageSize = PagedResult<CourseBatch>.DefaultPageSize)
    {
        if (!CanView) return Forbid();

        var query = _db.CourseBatches
            .AsNoTracking()
            .Where(b => b.Course == null || !b.Course.IsDeleted);

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(b => allowed.Contains(b.CourseId));

        if (courseId.HasValue)
            query = query.Where(b => b.CourseId == courseId.Value);

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(b => b.Status == status);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(b =>
                b.BatchCode.Contains(term) ||
                (b.Name != null && b.Name.Contains(term)) ||
                (b.Course != null && b.Course.CourseNameArabic != null && b.Course.CourseNameArabic.Contains(term)));
        }

        var batches = await query
            .Include(b => b.Course)
            .OrderByDescending(b => b.StartDate ?? b.CreatedAt)
            .ThenByDescending(b => b.BatchId)
            .ToPagedResultAsync(query, page, pageSize);

        await _capacity.LoadCountersAsync(batches.Items);

        ViewBag.Courses = await CoursesForPickerAsync();
        ViewBag.CourseId = courseId;
        ViewBag.Status = status;
        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        return View(batches);
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanView) return Forbid();

        var batch = await _db.CourseBatches
            .AsNoTracking()
            .Include(b => b.Course)
            .Include(b => b.Enrollments).ThenInclude(r => r.Student)
            .Include(b => b.Applications).ThenInclude(a => a.Student)
            .AsSplitQuery()
            .FirstOrDefaultAsync(b => b.BatchId == id);

        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        batch.OccupiedSeats = batch.Enrollments.Count(r => EnrollmentStatuses.OccupiesSeat(r.Status));
        batch.WaitlistedCount = batch.Applications.Count(a => a.Stage == ApplicationStages.Waitlisted);

        ViewBag.CanManage = CanManage;
        ViewBag.CloseReadiness = await _workflow.GetCloseReadinessAsync(id);
        ViewBag.SiblingBatches = await _db.CourseBatches
            .Where(b => b.CourseId == batch.CourseId && b.BatchId != batch.BatchId &&
                        b.Status != BatchStatuses.Cancelled && b.Status != BatchStatuses.Completed &&
                        b.Status != BatchStatuses.Draft)
            .OrderByDescending(b => b.StartDate ?? b.CreatedAt)
            .ToListAsync();
        return View(batch);
    }

    [HttpGet]
    public async Task<IActionResult> Create(int? courseId)
    {
        if (!CanManage) return Forbid();

        ViewBag.Courses = await CoursesForPickerAsync();
        ViewBag.Instructors = await InstructorsForPickerAsync();
        return View(new CourseBatch
        {
            CourseId = courseId ?? 0,
            Status = BatchStatuses.Draft,
            DeliveryMode = DeliveryModes.InPerson,
            Capacity = 0,
            SeatHoldHours = 72,
            PaymentPolicy = PaymentPolicies.AnyPayment,
            StartDate = DateTime.Today.AddDays(40),
            EndDate = DateTime.Today.AddDays(47)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CourseBatch batch)
    {
        if (!CanManage) return Forbid();

        var course = await _db.Courses.FirstOrDefaultAsync(c => c.CourseId == batch.CourseId);
        if (course == null || !User.CanAccessCourse(course.CourseId))
            return Forbid();

        if (string.IsNullOrWhiteSpace(batch.BatchCode))
            batch.BatchCode = await SuggestBatchCodeAsync(course.CourseId);

        batch.SelectedInstructorIds = CourseInstructorSync.NormalizeIds(batch.SelectedInstructorIds);
        foreach (var issue in await _courses.ValidateInstructorsAsync(batch.SelectedInstructorIds))
            ModelState.AddModelError(issue.Field, issue.Message);

        if (!await ValidateBatchAsync(batch))
        {
            ViewBag.Courses = await CoursesForPickerAsync();
            ViewBag.Instructors = await InstructorsForPickerAsync();
            return View(batch);
        }

        batch.CreatedAt = DateTime.Now;
        _db.CourseBatches.Add(batch);
        await _db.SaveChangesAsync();

        await CourseInstructorSync.SyncAsync(_db, batch.BatchId, batch.SelectedInstructorIds);
        var feeError = await BatchFeeSync.SyncCertificateFeeAsync(
            _db, batch.BatchId, batch.CertificateFeeAmount, batch.CertificateFeeName,
            batch.CertificateFeeDescription);
        if (feeError != null)
        {
            ModelState.AddModelError(nameof(batch.CertificateFeeAmount), feeError);
            ViewBag.Courses = await CoursesForPickerAsync();
            ViewBag.Instructors = await InstructorsForPickerAsync();
            return View(batch);
        }
        await _db.SaveChangesAsync();

        await _audit.LogAsync(User.Identity?.Name ?? "", "Create", "CourseBatch", batch.BatchId, null,
            $"{course.CourseNameArabic} / {batch.BatchCode}");

        TempData["Success"] = "تمت إضافة الدفعة بنجاح.";
        return RedirectToAction(nameof(Details), new { id = batch.BatchId });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        if (!CanManage) return Forbid();

        var batch = await _db.CourseBatches
            .Include(b => b.Course)
            .Include(b => b.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        batch.SelectedInstructorIds = batch.CourseInstructors
            .OrderBy(ci => ci.SortOrder)
            .ThenBy(ci => ci.CourseInstructorId)
            .Select(ci => ci.InstructorId)
            .ToList();
        batch.CertificateFeeAmount = batch.CertificateFee?.Amount ?? 0m;
        batch.CertificateFeeName = batch.CertificateFee?.Name;
        batch.CertificateFeeDescription = batch.CertificateFee?.Description;

        ViewBag.Courses = await CoursesForPickerAsync();
        ViewBag.Instructors = await InstructorsForPickerAsync();
        return View(batch);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, CourseBatch form)
    {
        if (!CanManage) return Forbid();

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        if (batch.Status is BatchStatuses.Completed or BatchStatuses.Cancelled)
        {
            TempData["Error"] = "لا يمكن تعديل دفعة منتهية أو ملغاة.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (form.CourseId != batch.CourseId && !User.CanAccessCourse(form.CourseId))
            return Forbid();

        form.BatchId = id;
        form.SelectedInstructorIds = CourseInstructorSync.NormalizeIds(form.SelectedInstructorIds);
        foreach (var issue in await _courses.ValidateInstructorsAsync(form.SelectedInstructorIds))
            ModelState.AddModelError(issue.Field, issue.Message);

        if (!await ValidateBatchAsync(form))
        {
            ViewBag.Courses = await CoursesForPickerAsync();
            ViewBag.Instructors = await InstructorsForPickerAsync();
            return View(form);
        }

        var occupied = await _db.Registrations.CountAsync(r =>
            r.BatchId == id && EnrollmentStatuses.OccupiesSeat(r.Status));
        if (form.Capacity > 0 && form.Capacity < occupied)
        {
            ModelState.AddModelError(nameof(form.Capacity),
                $"السعة لا يمكن أن تقل عن عدد المقاعد المشغولة ({occupied}).");
            ViewBag.Courses = await CoursesForPickerAsync();
            return View(form);
        }

        var previousCapacity = batch.Capacity;
        batch.CourseId = form.CourseId;
        batch.BatchCode = form.BatchCode.Trim();
        batch.Name = form.Name;
        batch.StartDate = form.StartDate;
        batch.EndDate = form.EndDate;
        batch.Schedule = form.Schedule;
        batch.DeliveryMode = form.DeliveryMode;
        batch.Location = form.Location;
        batch.Capacity = form.Capacity;
        batch.Price = form.Price;
        batch.DiscountType = form.DiscountType;
        batch.DiscountValue = form.DiscountValue;
        batch.SeatHoldHours = form.SeatHoldHours;
        batch.PaymentPolicy = form.PaymentPolicy;

        await _db.SaveChangesAsync();
        await CourseInstructorSync.SyncAsync(_db, batch.BatchId, form.SelectedInstructorIds);
        var feeError = await BatchFeeSync.SyncCertificateFeeAsync(
            _db, batch.BatchId, form.CertificateFeeAmount, form.CertificateFeeName,
            form.CertificateFeeDescription);
        if (feeError != null)
        {
            ModelState.AddModelError(nameof(form.CertificateFeeAmount), feeError);
            ViewBag.Courses = await CoursesForPickerAsync();
            ViewBag.Instructors = await InstructorsForPickerAsync();
            return View(form);
        }
        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "CourseBatch", batch.BatchId, null, batch.BatchCode);

        var promoted = 0;
        var expanded = batch.Capacity == 0 || batch.Capacity > previousCapacity;
        if (expanded)
        {
            try
            {
                promoted = await _workflow.PromoteWaitlistAsync(batch.BatchId, User.Identity?.Name ?? "admin");
            }
            catch (InvalidOperationException)
            {
                // Promotion is best-effort when the batch itself is not in a promotable state.
            }
        }

        TempData["Success"] = promoted > 0
            ? $"تم تحديث الدفعة وترقية {promoted} من قائمة الانتظار."
            : "تم تحديث الدفعة.";
        return RedirectToAction(nameof(Details), new { id = batch.BatchId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(int id, string status)
    {
        if (!CanManage) return Forbid();

        var allowed = new[]
        {
            BatchStatuses.Draft, BatchStatuses.Published, BatchStatuses.Open,
            BatchStatuses.InProgress, BatchStatuses.Completed, BatchStatuses.Cancelled
        };

        if (!allowed.Contains(status)) return BadRequest();

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        var previous = batch.Status;
        if (previous == status)
            return RedirectToAction(nameof(Details), new { id });

        if (!BatchStatuses.CanTransition(previous, status))
        {
            TempData["Error"] =
                $"لا يمكن الانتقال من «{BatchStatuses.Label(previous)}» إلى «{BatchStatuses.Label(status)}».";
            return RedirectToAction(nameof(Details), new { id });
        }

        var by = User.Identity?.Name ?? "admin";

        if (status is BatchStatuses.Published or BatchStatuses.Open)
        {
            var course = await _db.Courses.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CourseId == batch.CourseId);
            if (course is null || course.IsDeleted || course.Status != CourseStatuses.Published)
            {
                TempData["Error"] = "انشر الدورة أولاً قبل نشر الدفعة أو فتح التسجيل.";
                return RedirectToAction(nameof(Details), new { id });
            }
        }

        if (status == BatchStatuses.Open && (!batch.StartDate.HasValue || !batch.EndDate.HasValue))
        {
            TempData["Error"] = "أدخل تاريخ بداية ونهاية الدفعة قبل فتح التسجيل.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (status == BatchStatuses.Completed)
        {
            try
            {
                await _workflow.CompleteBatchAsync(id, by);
                TempData["Success"] = "تم إغلاق الدفعة بعد اجتياز قائمة التحقق.";
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        if (status == BatchStatuses.Cancelled)
        {
            try
            {
                await _workflow.CancelBatchAsync(id, by);
                TempData["Success"] = "تم إلغاء الدفعة.";
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        if (status == BatchStatuses.Draft)
        {
            var hasData = await _db.Registrations.AnyAsync(r => r.BatchId == id) ||
                          await _db.Applications.AnyAsync(a => a.BatchId == id);
            if (hasData)
            {
                TempData["Error"] = "لا يمكن إرجاع دفعة لديها طلبات أو قيود إلى المسودة.";
                return RedirectToAction(nameof(Details), new { id });
            }
        }

        batch.Status = status;
        await _db.SaveChangesAsync();

        await _audit.LogAsync(by, "Status", "CourseBatch", batch.BatchId, previous, status);
        TempData["Success"] = $"حالة الدفعة الآن: {BatchStatuses.Label(status)}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteEnrollment(int id, int enrollmentId, string? note)
    {
        if (!CanManage) return Forbid();

        var batch = await _db.CourseBatches.AsNoTracking().FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        try
        {
            await _workflow.CompleteEnrollmentAsync(enrollmentId, User.Identity?.Name ?? "admin", note);
            TempData["Success"] = "تم تسجيل إكمال القيد.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PromoteWaitlist(int id)
    {
        if (!CanManage) return Forbid();

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        try
        {
            var promoted = await _workflow.PromoteWaitlistAsync(id, User.Identity?.Name ?? "admin");
            TempData["Success"] = promoted > 0
                ? $"تمت ترقية {promoted} من قائمة الانتظار."
                : "لا توجد مقاعد متاحة أو لا يوجد منتظرون.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>Copies a batch into a fresh draft so the next intake starts from the previous one.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Duplicate(int id)
    {
        if (!CanManage) return Forbid();

        var source = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == id);
        if (source == null) return NotFound();
        if (!User.CanAccessCourse(source.CourseId)) return Forbid();

        var copy = new CourseBatch
        {
            CourseId = source.CourseId,
            BatchCode = await SuggestBatchCodeAsync(source.CourseId),
            Name = source.Name,
            Schedule = source.Schedule,
            DeliveryMode = source.DeliveryMode,
            Location = source.Location,
            Capacity = source.Capacity,
            Price = source.Price,
            DiscountType = source.DiscountType,
            DiscountValue = source.DiscountValue,
            SeatHoldHours = source.SeatHoldHours,
            PaymentPolicy = source.PaymentPolicy,
            Status = BatchStatuses.Draft,
            CreatedAt = DateTime.Now
        };

        _db.CourseBatches.Add(copy);
        await _db.SaveChangesAsync();

        var sourceInstructors = await _db.CourseInstructors
            .Where(ci => ci.BatchId == source.BatchId)
            .ToListAsync();
        foreach (var row in sourceInstructors)
        {
            _db.CourseInstructors.Add(new CourseInstructor
            {
                BatchId = copy.BatchId,
                InstructorId = row.InstructorId,
                SortOrder = row.SortOrder
            });
        }

        var sourceFees = await _db.CourseFees
            .Where(f => f.BatchId == source.BatchId)
            .ToListAsync();
        foreach (var fee in sourceFees)
        {
            _db.CourseFees.Add(new CourseFee
            {
                BatchId = copy.BatchId,
                Name = fee.Name,
                FeeType = fee.FeeType,
                Description = fee.Description,
                Amount = fee.Amount,
                IsOptional = fee.IsOptional,
                IsActive = fee.IsActive,
                SortOrder = fee.SortOrder,
                CreatedAt = DateTime.Now
            });
        }
        await _db.SaveChangesAsync();

        await _audit.LogAsync(User.Identity?.Name ?? "", "Duplicate", "CourseBatch", copy.BatchId, id.ToString(), copy.BatchCode);
        TempData["Success"] = "تم إنشاء نسخة جديدة من الدفعة كمسودة.";
        return RedirectToAction(nameof(Edit), new { id = copy.BatchId });
    }

    private async Task<bool> ValidateBatchAsync(CourseBatch batch)
    {
        if (string.IsNullOrWhiteSpace(batch.BatchCode))
            ModelState.AddModelError(nameof(batch.BatchCode), "رمز الدفعة مطلوب.");

        if (batch.Capacity < 0)
            ModelState.AddModelError(nameof(batch.Capacity), "السعة لا يمكن أن تكون سالبة.");

        if (batch.StartDate.HasValue && batch.EndDate.HasValue && batch.EndDate < batch.StartDate)
            ModelState.AddModelError(nameof(batch.EndDate), "تاريخ النهاية يجب أن يكون بعد البداية.");

        if (await _db.CourseBatches.AnyAsync(b =>
                b.CourseId == batch.CourseId &&
                b.BatchCode == batch.BatchCode &&
                b.BatchId != batch.BatchId))
            ModelState.AddModelError(nameof(batch.BatchCode), "رمز الدفعة مستخدم في هذه الدورة.");

        return ModelState.IsValid;
    }

    private async Task<string> SuggestBatchCodeAsync(int courseId)
    {
        var year = DateTime.Now.Year;
        for (var suffix = 1; suffix < 1000; suffix++)
        {
            var code = $"B-{year}-{suffix:D3}";
            if (!await _db.CourseBatches.AnyAsync(b => b.CourseId == courseId && b.BatchCode == code))
                return code;
        }

        return $"B-{year}-{Guid.NewGuid():N}"[..12];
    }

    private async Task<List<Instructor>> InstructorsForPickerAsync() =>
        await _db.Instructors
            .Where(i => i.IsActive)
            .OrderBy(i => i.FullName)
            .ToListAsync();

    private async Task<List<Course>> CoursesForPickerAsync()
    {
        var query = _db.Courses.Where(c => !c.IsDeleted);
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(c => allowed.Contains(c.CourseId));

        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync();
    }
}
