using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

[Authorize]
public class PosController : Controller
{
    private const int MaxResults = 150;

    private readonly ECertDbContext _db;
    private readonly SystemSettingsService _settings;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly BatchCapacityService _capacity;
    private readonly ApplicationIdentityService _identity;

    public PosController(
        ECertDbContext db,
        SystemSettingsService settings,
        EnrollmentWorkflowService workflow,
        BatchCapacityService capacity,
        ApplicationIdentityService identity)
    {
        _db = db;
        _settings = settings;
        _workflow = workflow;
        _capacity = capacity;
        _identity = identity;
    }

    private bool CanView => User.HasAnyPermission(AdminPermissions.ManagePayments, AdminPermissions.ViewPayments);
    private bool CanManage => User.HasPermission(AdminPermissions.ManagePayments);
    private bool CanRegister => User.HasPermission(AdminPermissions.ManageApplications);
    private bool CanResolveIdentity => User.HasPermission(AdminPermissions.ManageApplications);
    private bool CanManageStudents => User.HasPermission(AdminPermissions.ManageStudents);

    public async Task<IActionResult> Index(
        string? search, string? filter, string? mode, int? studentId, int? courseId, int? batchId)
    {
        if (!CanView && !CanRegister) return Forbid();

        var registerMode = string.Equals(mode, "register", StringComparison.OrdinalIgnoreCase)
            || studentId.HasValue || courseId.HasValue || batchId.HasValue;

        filter = filter?.ToLowerInvariant() is "partial" or "today" ? filter.ToLowerInvariant() : "open";
        var today = DateTime.Today;
        var tomorrow = today.AddDays(1);

        var invoices = new List<Invoice>();
        var openCount = 0;
        var partialCount = 0;
        var todayCount = 0;
        var todayCollected = 0m;
        var unresolvedCount = 0;
        IReadOnlyList<PosIdentityApplication> identityApplications = Array.Empty<PosIdentityApplication>();

        // A registration-only user may open the till to enrol people; the money panels stay hidden.
        if (CanView)
        {
            var openQuery = _db.Invoices.AsNoTracking()
                .InScope(User)
                .Where(i => i.Status != "Cancelled" && i.TotalAmount > i.PaidAmount);

            invoices = await openQuery
                .Include(i => i.Registration).ThenInclude(r => r!.Student)
                .Include(i => i.Registration).ThenInclude(r => r!.Course)
                .Include(i => i.Registration).ThenInclude(r => r!.Batch)
                .OrderBy(i => i.DueDate == null)
                .ThenBy(i => i.DueDate)
                .ThenBy(i => i.CreatedAt)
                .Take(MaxResults)
                .ToListAsync();

            openCount = await openQuery.CountAsync();
            partialCount = await openQuery.CountAsync(i => i.PaidAmount > 0);
            todayCount = await openQuery.CountAsync(i => i.DueDate >= today && i.DueDate < tomorrow);
            todayCollected = await _db.Payments.AsNoTracking()
                .InScope(User)
                .Where(p => !p.IsCancelled && p.PaymentDate >= today && p.PaymentDate < tomorrow)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            unresolvedCount = await _db.Applications.AsNoTracking()
                .InScope(User)
                .CountAsync(a => a.StudentId == null || a.IdentityStatus == ApplicationIdentityStatuses.Unresolved);
            identityApplications = await _identity.GetPosQueueAsync(8, User.AllowedCourseIds());
        }

        var courseEntities = await _db.Courses.AsNoTracking()
            .InScope(User)
            .Where(c => !c.IsDeleted && c.Status == CourseStatuses.Published)
            .Include(c => c.Batches).ThenInclude(b => b.Fees)
            .OrderBy(c => c.CourseNameArabic ?? c.CourseName)
            .Take(40)
            .ToListAsync();

        var registrationBatches = courseEntities
            .SelectMany(c => c.Batches)
            .Where(b => b.Status is not (BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed))
            .ToList();
        await _capacity.LoadCountersAsync(registrationBatches);

        var registrationCourses = courseEntities
            .Select(c => new PosCourseOption
            {
                CourseId = c.CourseId,
                Name = c.CourseNameArabic ?? c.CourseName,
                Meta = c.DurationText,
                Price = c.Batches
                    .Where(b => b.Status is not (BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed))
                    .Select(b => b.FinalPrice)
                    .DefaultIfEmpty(0m)
                    .Min(),
                CertificateFee = c.Batches
                    .Where(b => b.Status is not (BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed))
                    .Select(b => b.CertificateFee?.Amount ?? 0m)
                    .DefaultIfEmpty(0m)
                    .Max(),
                CertificateFeeName = c.Batches
                    .Select(b => b.CertificateFee?.Name)
                    .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                RequiresAcademicDetails = c.RequiresAcademicDetails,
                Batches = c.Batches
                    .Where(b => b.Status is not (BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed))
                    .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
                    .ThenBy(b => b.BatchId)
                    .Select(b => new PosBatchOption
                    {
                        BatchId = b.BatchId,
                        Code = b.BatchCode,
                        Name = b.Name,
                        Seats = b.Capacity > 0 ? b.RemainingSeats : null,
                        Price = b.FinalPrice,
                        CertificateFee = b.CertificateFee?.Amount ?? 0m,
                        CertificateFeeName = b.CertificateFee?.Name,
                        Duration = b.DurationText,
                        StartDate = b.StartDate?.ToString("yyyy-MM-dd"),
                        IsFull = b.IsFull
                    })
                    .ToList()
            })
            .Where(c => c.Batches.Count > 0)
            .ToList();

        var academicCatalog = new PosAcademicCatalog
        {
            Universities = await _db.Universities.AsNoTracking()
                .Where(u => u.IsActive)
                .OrderBy(u => u.UniversityName)
                .Select(u => new PosUniversityOption { UniversityId = u.UniversityId, Name = u.UniversityName })
                .ToListAsync(),
            Colleges = await _db.Colleges.AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.CollegeName)
                .Select(c => new PosCollegeOption
                {
                    CollegeId = c.CollegeId,
                    UniversityId = c.UniversityId,
                    Name = c.CollegeName
                })
                .ToListAsync(),
            Specializations = await _db.AcademicSpecializations.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.SpecializationName)
                .Select(s => new PosSpecializationOption
                {
                    AcademicSpecializationId = s.AcademicSpecializationId,
                    CollegeId = s.CollegeId,
                    Name = s.SpecializationName
                })
                .ToListAsync(),
            Levels = await _db.AcademicLevelOptions.AsNoTracking()
                .Where(l => l.IsActive)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.LevelName)
                .Select(l => new PosLevelOption
                {
                    AcademicLevelOptionId = l.AcademicLevelOptionId,
                    AcademicSpecializationId = l.AcademicSpecializationId,
                    Name = l.LevelName
                })
                .ToListAsync()
        };

        PosInitialStudent? initialStudent = null;
        if (studentId is int sid && CanRegister)
        {
            var student = await _db.Students.AsNoTracking()
                .Where(s => s.StudentId == sid && s.Status != StudentStatuses.Merged)
                .Select(s => new
                {
                    s.StudentId,
                    Name = s.FullNameArabic ?? s.FullName,
                    s.FullNameEnglish,
                    s.Phone,
                    s.Gender,
                    s.Email,
                    s.StudentNumber,
                    s.UniversityId,
                    s.CollegeId,
                    s.AcademicSpecializationId,
                    s.AcademicLevel
                })
                .FirstOrDefaultAsync();

            if (student is not null)
            {
                var enrolledCourseIds = await _db.Registrations.AsNoTracking()
                    .Where(r => r.StudentId == sid &&
                                r.Status != EnrollmentStatuses.Cancelled &&
                                r.Status != EnrollmentStatuses.Rejected &&
                                r.Status != EnrollmentStatuses.Withdrawn)
                    .Select(r => r.CourseId)
                    .Distinct()
                    .ToListAsync();

                initialStudent = new PosInitialStudent
                {
                    Id = student.StudentId,
                    Name = student.Name,
                    EnglishName = student.FullNameEnglish,
                    Phone = student.Phone,
                    Gender = student.Gender,
                    Email = student.Email,
                    StudentNumber = student.StudentNumber,
                    UniversityId = student.UniversityId,
                    CollegeId = student.CollegeId,
                    AcademicSpecializationId = student.AcademicSpecializationId,
                    AcademicLevel = student.AcademicLevel,
                    Courses = enrolledCourseIds.Count,
                    Initials = Initials(student.Name),
                    EnrolledCourseIds = enrolledCourseIds
                };
            }
        }

        ViewBag.CanManage = CanManage;
        ViewBag.CanRegister = CanRegister;
        ViewBag.Currency = await _settings.GetCurrencySymbolAsync();
        return View(new PosViewModel
        {
            Search = search,
            Filter = filter,
            Invoices = invoices,
            UnresolvedCount = unresolvedCount,
            OpenCount = openCount,
            PartialCount = partialCount,
            TodayCount = todayCount,
            TodayCollected = todayCollected,
            CanRegister = CanRegister,
            CanPay = CanManage,
            RegisterMode = registerMode,
            InitialStudent = initialStudent,
            InitialCourseId = courseId,
            InitialBatchId = batchId,
            CanResolveIdentity = CanResolveIdentity,
            CanManageStudents = CanManageStudents,
            RegistrationCourses = registrationCourses,
            AcademicCatalog = academicCatalog,
            IdentityApplications = identityApplications
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IdentityLink(int id, int studentId, bool phoneVerified)
    {
        if (!CanRegister) return Forbid();
        var result = await _identity.LinkToStudentAsync(
            id, studentId, User.Identity?.Name ?? "admin", null, phoneVerified, User.AllowedCourseIds());
        return Json(new
        {
            ok = result.Ok,
            error = result.Error,
            message = result.Ok ? "تم ربط الطلب بالطالب." : null
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IdentityCreateStudent(int id, bool phoneVerified)
    {
        if (!CanManageStudents) return Forbid();
        var result = await _identity.CreateStudentAsync(
            id, User.Identity?.Name ?? "admin", null, phoneVerified, User.AllowedCourseIds());
        return Json(new
        {
            ok = result.Ok,
            error = result.Error,
            message = result.Ok ? "أُنشئ الطالب ورُبط به الطلب." : null
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IdentityConfirmPhone(int id)
    {
        if (!CanRegister) return Forbid();
        var result = await _identity.ConfirmPhoneAsync(
            id, User.Identity?.Name ?? "admin", User.AllowedCourseIds());
        return Json(new
        {
            ok = result.Ok,
            error = result.Error,
            message = result.Ok ? "تم تأكيد التحقق من الهاتف." : null
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IdentityDelete(int id, string? reason)
    {
        if (!CanRegister) return Forbid();
        var result = await _identity.SoftDeleteAsync(
            id, User.Identity?.Name ?? "admin", reason, User.AllowedCourseIds());
        return Json(new
        {
            ok = result.Ok,
            error = result.Error,
            message = result.Ok ? "نُقل الطلب إلى المهملات." : null
        });
    }

    [HttpGet]
    public async Task<IActionResult> StudentSearch(string? q)
    {
        if (!CanRegister) return Forbid();

        var term = q?.Trim();
        if (string.IsNullOrWhiteSpace(term))
            return Json(Array.Empty<object>());

        var students = await _db.Students.AsNoTracking()
            .Where(s => s.Status != StudentStatuses.Merged &&
                        (s.FullName.Contains(term) ||
                         (s.FullNameArabic != null && s.FullNameArabic.Contains(term)) ||
                         s.Phone.Contains(term) ||
                         s.StudentNumber.Contains(term)))
            .OrderBy(s => s.FullNameArabic ?? s.FullName)
            .Take(8)
            .Select(s => new
            {
                id = s.StudentId,
                name = s.FullNameArabic ?? s.FullName,
                englishName = s.FullNameEnglish,
                phone = s.Phone,
                gender = s.Gender,
                email = s.Email,
                studentNumber = s.StudentNumber,
                universityId = s.UniversityId,
                collegeId = s.CollegeId,
                academicSpecializationId = s.AcademicSpecializationId,
                academicLevel = s.AcademicLevel,
                courses = _db.Registrations.Count(r => r.StudentId == s.StudentId)
            })
            .ToListAsync();

        return Json(students.Select(s => new
        {
            s.id,
            s.name,
            s.englishName,
            s.phone,
            s.gender,
            s.email,
            s.studentNumber,
            s.universityId,
            s.collegeId,
            s.academicSpecializationId,
            s.academicLevel,
            s.courses,
            initials = Initials(s.name)
        }));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateRegistration([FromForm] PosRegistrationRequest request)
    {
        if (!CanRegister) return Forbid();

        var batch = await _db.CourseBatches
            .Include(b => b.Course)
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == request.BatchId);
        if (batch?.Course is null || batch.Course.IsDeleted || batch.Course.Status != CourseStatuses.Published)
            return BadRequest(new { error = "الدورة غير متاحة للتسجيل حالياً." });
        if (batch.Status is BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed)
            return BadRequest(new { error = "لا يمكن التسجيل في دفعة مسودة أو ملغاة أو منتهية." });
        if (!User.CanAccessCourse(batch.CourseId))
            return Forbid();

        Student? selectedStudent = null;
        StudentProfile profile;
        if (request.StudentId is int studentId)
        {
            selectedStudent = await _db.Students.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StudentId == studentId && s.Status != StudentStatuses.Merged);
            if (selectedStudent is null)
                return BadRequest(new { error = "الطالب المحدد غير موجود أو ملفه مدموج." });

            profile = new StudentProfile
            {
                FullNameArabic = selectedStudent.FullNameArabic ?? selectedStudent.FullName,
                FullNameEnglish = selectedStudent.FullNameEnglish ?? string.Empty,
                Gender = selectedStudent.Gender,
                Phone = selectedStudent.Phone,
                Email = selectedStudent.Email
            };
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.FullNameArabic))
                return BadRequest(new { error = "الاسم بالعربية مطلوب." });
            var phone = PhoneNumbers.Normalize(request.Phone);
            if (phone is null)
                return BadRequest(new { error = "أدخل رقم هاتف صحيحاً: أرقام فقط، من 7 إلى 15 رقماً." });
            if (request.Gender is not ("Male" or "Female"))
                return BadRequest(new { error = "اختر الجنس من القائمة." });

            profile = new StudentProfile
            {
                FullNameArabic = request.FullNameArabic.Trim(),
                FullNameEnglish = request.FullNameEnglish?.Trim() ?? string.Empty,
                Gender = request.Gender,
                Phone = phone,
                Email = StudentDirectoryService.NormalizeEmail(request.Email)
            };
        }

        var academic = await ResolvePosAcademicAsync(batch.Course, request, selectedStudent);
        if (academic.Error is not null)
            return BadRequest(new { error = academic.Error });

        profile = new StudentProfile
        {
            FullNameArabic = profile.FullNameArabic,
            FullNameEnglish = profile.FullNameEnglish,
            Gender = profile.Gender,
            Phone = profile.Phone,
            Email = profile.Email,
            UniversityId = academic.University?.UniversityId,
            CollegeId = academic.College?.CollegeId,
            AcademicSpecializationId = academic.Specialization?.AcademicSpecializationId,
            AcademicLevel = academic.Level,
            UniversityNameSnapshot = academic.University?.UniversityName,
            CollegeNameSnapshot = academic.College?.CollegeName,
            SpecializationNameSnapshot = academic.Specialization?.SpecializationName
        };

        var processedBy = User.Identity?.Name ?? "System";

        var knownStudentId = selectedStudent?.StudentId ?? await _db.Students.AsNoTracking()
            .Where(s => s.Phone == profile.Phone && s.Status != StudentStatuses.Merged)
            .Select(s => (int?)s.StudentId)
            .FirstOrDefaultAsync();

        if (knownStudentId is int sid)
        {
            var pendingApplication = await _db.Applications.AsNoTracking()
                .Where(a => a.StudentId == sid && a.CourseId == batch.CourseId &&
                            (a.Stage == ApplicationStages.UnderReview ||
                             a.Stage == ApplicationStages.Waitlisted ||
                             a.Stage == ApplicationStages.CorrectionRequested))
                .OrderByDescending(a => a.SubmittedAt)
                .Select(a => new { a.ApplicationId, a.ApplicationNumber })
                .FirstOrDefaultAsync();
            if (pendingApplication is not null)
                return BadRequest(new
                {
                    error = $"لدى الطالب طلب قائم ({pendingApplication.ApplicationNumber}) لهذه الدورة — راجعه أو انقله من شاشة الطلبات.",
                    detailsUrl = Url.Action("Index", "Applications", new { reviewId = pendingApplication.ApplicationId })
                });

            var activeEnrollment = await _db.Registrations.AsNoTracking()
                .Where(r => r.StudentId == sid && r.CourseId == batch.CourseId &&
                            (r.Status == EnrollmentStatuses.PendingPayment ||
                             r.Status == EnrollmentStatuses.Accepted ||
                             r.Status == EnrollmentStatuses.Suspended))
                .OrderByDescending(r => r.RegistrationDate)
                .FirstOrDefaultAsync();

            if (activeEnrollment is not null)
            {
                if (activeEnrollment.BatchId == batch.BatchId)
                    return BadRequest(new { error = "الطالب مسجّل بالفعل في هذه الدفعة. اختر دفعة أخرى للنقل." });

                try
                {
                    await _workflow.TransferAsync(activeEnrollment.RegistrationId, batch.BatchId, processedBy);
                }
                catch (InvalidOperationException ex)
                {
                    return BadRequest(new { error = ex.Message });
                }

                var movedInvoice = await _db.Invoices.AsNoTracking()
                    .FirstOrDefaultAsync(i => i.RegistrationId == activeEnrollment.RegistrationId);
                return Ok(new
                {
                    ok = true,
                    transferred = true,
                    invoiceId = movedInvoice?.InvoiceId,
                    invoiceNumber = movedInvoice?.InvoiceNumber,
                    waitlisted = false,
                    message = $"الطالب مسجّل في هذه الدورة؛ نُقل إلى الدفعة {batch.BatchCode} بدلاً من إنشاء قيد جديد."
                });
            }
        }

        Application application;
        try
        {
            application = await _workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batch.BatchId,
                Profile = profile,
                Source = ApplicationSources.Staff,
                CreatedBy = processedBy,
                BypassRegistrationWindow = true,
                CertificateFeeSelected = request.CertificateFeeSelected
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        Application approved;
        try
        {
            approved = await _workflow.ApproveAsync(application.ApplicationId, processedBy);
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new
            {
                ok = true,
                review = true,
                applicationId = application.ApplicationId,
                applicationNumber = application.ApplicationNumber,
                invoiceId = (int?)null,
                invoiceNumber = (string?)null,
                waitlisted = false,
                detailsUrl = Url.Action("Index", "Applications", new { reviewId = application.ApplicationId }),
                message = $"أُنشئ الطلب {application.ApplicationNumber}، لكن تعذّر اعتماده: {ex.Message}"
            });
        }

        var invoice = approved.EnrollmentId is int enrollmentId
            ? await _db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.RegistrationId == enrollmentId)
            : null;
        var waitlisted = approved.Stage == ApplicationStages.Waitlisted;

        return Ok(new
        {
            ok = true,
            review = false,
            applicationId = application.ApplicationId,
            applicationNumber = application.ApplicationNumber,
            invoiceId = invoice?.InvoiceId,
            invoiceNumber = invoice?.InvoiceNumber,
            waitlisted,
            detailsUrl = Url.Action("Index", "Applications", new { reviewId = application.ApplicationId }),
            message = waitlisted
                ? $"أُنشئ الطلب {application.ApplicationNumber} لكن الدفعة ممتلئة؛ بقي في قائمة الانتظار دون فاتورة."
                : invoice is null
                    ? $"أُنشئ الطلب {application.ApplicationNumber}."
                    : $"أُنشئ الطلب {application.ApplicationNumber} والفاتورة {invoice.InvoiceNumber}."
        });
    }

    private async Task<PosAcademicResolution> ResolvePosAcademicAsync(
        Course course, PosRegistrationRequest request, Student? student)
    {
        var required = course.RequiresAcademicDetails;
        var requestHasAny = request.UniversityId.HasValue || request.CollegeId.HasValue ||
                            request.AcademicSpecializationId.HasValue || request.AcademicLevelOptionId.HasValue;
        if (!required && !requestHasAny)
            return new PosAcademicResolution(null, null, null, null, null);

        var universityId = request.UniversityId ?? (required ? student?.UniversityId : null);
        var collegeId = request.CollegeId ?? (required ? student?.CollegeId : null);
        var specializationId = request.AcademicSpecializationId ?? (required ? student?.AcademicSpecializationId : null);
        var levelName = required ? student?.AcademicLevel : null;

        if (request.AcademicLevelOptionId is int levelOptionId)
        {
            var level = await _db.AcademicLevelOptions.AsNoTracking()
                .FirstOrDefaultAsync(l => l.AcademicLevelOptionId == levelOptionId && l.IsActive);
            if (level is null)
                return PosAcademicResolution.Failed("المستوى الدراسي المختار غير صحيح.");
            levelName = level.LevelName;
        }

        if (!universityId.HasValue || !collegeId.HasValue || !specializationId.HasValue ||
            string.IsNullOrWhiteSpace(levelName))
            return PosAcademicResolution.Failed("هذه الدورة تتطلب البيانات الجامعية: الجامعة والكلية والتخصص والمستوى.");

        var university = await _db.Universities.AsNoTracking()
            .FirstOrDefaultAsync(u => u.UniversityId == universityId.Value && u.IsActive);
        var college = await _db.Colleges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CollegeId == collegeId.Value && c.UniversityId == universityId.Value && c.IsActive);
        var specialization = await _db.AcademicSpecializations.AsNoTracking()
            .FirstOrDefaultAsync(s => s.AcademicSpecializationId == specializationId.Value &&
                                      s.CollegeId == collegeId.Value && s.IsActive);

        if (university is null)
            return PosAcademicResolution.Failed("الجامعة المختارة غير موجودة.");
        if (college is null)
            return PosAcademicResolution.Failed("الكلية المختارة لا تنتمي إلى الجامعة.");
        if (specialization is null)
            return PosAcademicResolution.Failed("التخصص المختار لا ينتمي إلى الكلية.");

        if (request.AcademicLevelOptionId is int selectedLevelId &&
            !await _db.AcademicLevelOptions.AsNoTracking().AnyAsync(l =>
                l.AcademicLevelOptionId == selectedLevelId &&
                l.AcademicSpecializationId == specialization.AcademicSpecializationId))
            return PosAcademicResolution.Failed("المستوى الدراسي المختار لا ينتمي إلى التخصص.");

        return new PosAcademicResolution(university, college, specialization, levelName.Trim(), null);
    }

    private sealed record PosAcademicResolution(
        University? University,
        College? College,
        AcademicSpecialization? Specialization,
        string? Level,
        string? Error)
    {
        public static PosAcademicResolution Failed(string error) => new(null, null, null, null, error);
    }

    private static string Initials(string? name)
    {
        var parts = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1
            ? string.Concat(parts[0][0], parts[1][0])
            : parts.Length == 1 ? parts[0][..Math.Min(2, parts[0].Length)] : "؟";
    }
}
