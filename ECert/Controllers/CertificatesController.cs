using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Services.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

[Authorize]
public class CertificatesController : Controller
{
    private const string InvalidVerifyMessage = "رقم الشهادة غير صحيح أو غير موجود.";

    private string InstitutionName =>
        _configuration["Institution:Name"] is { Length: > 0 } name ? name : "مركز التدريب";
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    private readonly NotificationService _notify;
    private readonly CertificateSecurityService _certificateSecurity;
    private readonly VerifyRequestGuardService _verifyGuard;
    private readonly IConfiguration _configuration;
    private readonly TurnstileService _turnstile;
    private readonly CertificateRenderService _renderService;
    private readonly CertificateExportSettingsService _exportSettings;
    private readonly CertificateQrService _qrService;
    private readonly CertificateQueryService _queryService;
    private readonly CertificateExportService _exportService;
    private readonly WhatsAppSettingsService _whatsApp;
    private readonly ILogger<CertificatesController> _logger;

    public CertificatesController(
        ECertDbContext db,
        AuditLogService audit,
        NotificationService notify,
        CertificateSecurityService certificateSecurity,
        VerifyRequestGuardService verifyGuard,
        IConfiguration configuration,
        TurnstileService turnstile,
        CertificateRenderService renderService,
        CertificateExportSettingsService exportSettings,
        CertificateQrService qrService,
        CertificateQueryService queryService,
        CertificateExportService exportService,
        WhatsAppSettingsService whatsApp,
        ILogger<CertificatesController> logger)
    {
        _db = db;
        _audit = audit;
        _notify = notify;
        _certificateSecurity = certificateSecurity;
        _verifyGuard = verifyGuard;
        _configuration = configuration;
        _turnstile = turnstile;
        _renderService = renderService;
        _exportSettings = exportSettings;
        _qrService = qrService;
        _queryService = queryService;
        _exportService = exportService;
        _whatsApp = whatsApp;
        _logger = logger;
    }

    private bool HasPermission(string perm) => User.HasClaim(c => c.Type == "Permission" && c.Value == perm);

    [HttpGet]
    public async Task<IActionResult> Index(string? search, int? courseId, DateTime? issueFrom, DateTime? issueTo)
    {
        if (!User.HasAnyPermission(AdminPermissions.IssueCertificates, AdminPermissions.ViewCertificates)) return Forbid();

        var read = await _queryService.GetIndexAsync(
            new CertificateIndexFilter(search, courseId, issueFrom, issueTo),
            User.AllowedCourseIds());

        var model = new CertificateIndexPageViewModel
        {
            Search = search,
            CourseId = courseId,
            IssueFrom = issueFrom,
            IssueTo = issueTo,
            Courses = read.Courses,
            Certificates = read.Certificates,
            CanManage = HasPermission(AdminPermissions.IssueCertificates),
            VerificationUrls = read.Certificates.ToDictionary(
                c => c.CertificateId,
                c => BuildVerificationUrl(c))
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Issue(int? courseId, int? batchId,
        DateTime? registrationFrom, DateTime? registrationTo)
    {
        if (!HasPermission("issue-certificates")) return Forbid();

        var read = await _queryService.GetIssueAsync(
            new CertificateIssueFilter(courseId, batchId, registrationFrom, registrationTo),
            User.AllowedCourseIds());

        var model = new CertificateIssuePageViewModel
        {
            CourseId = courseId,
            BatchId = batchId,
            RegistrationFrom = registrationFrom,
            RegistrationTo = registrationTo,
            Courses = read.Courses,
            Batches = read.Batches,
            EligibleRegistrations = read.EligibleRegistrations
        };

        return View(model);
    }

    [HttpGet]
    public IActionResult IssueBulk()
    {
        if (!HasPermission("issue-certificates")) return Forbid();

        TempData["Error"] = "افتح صفحة إصدار الشهادات وحدد المتدربين قبل تنفيذ الإصدار.";
        return RedirectToAction(nameof(Issue));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IssueBulk(int[] registrationIds, string? certificatePrefix)
    {
        if (!HasPermission("issue-certificates")) return Forbid();

        var ids = registrationIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
        var idList = ids.ToList();
        if (idList.Count == 0)
        {
            TempData["Error"] = "الرجاء تحديد متدرب واحد على الأقل لإصدار الشهادات.";
            return RedirectToAction(nameof(Issue));
        }

        string normalizedCertificatePrefix;
        try
        {
            normalizedCertificatePrefix = _certificateSecurity.NormalizeCertificatePrefix(certificatePrefix);
        }
        catch (ArgumentException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToAction(nameof(Issue));
        }

        var registrations = await _queryService.GetIssueCandidatesAsync(idList, User.AllowedCourseIds());
        var (eligible, blockedCount) = await _queryService.EvaluateEligibilityAsync(registrations);
        registrations = eligible;

        if (!registrations.Any())
        {
            TempData["Error"] = blockedCount > 0
                ? "لا يمكن إصدار الشهادات المحددة: لم تُفعّل رسوم الشهادة أو لم تُسدد الفاتورة بالكامل."
                : "العناصر المحددة غير مؤهلة لإصدار الشهادات أو تم إصدارها مسبقاً.";
            return RedirectToAction(nameof(Issue));
        }

        var issuedCertificates = new List<Certificate>();
        var reservedCertificateNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reservedPublicIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reservedVerificationCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var transaction = await _db.Database.BeginTransactionAsync();

        foreach (var registration in registrations)
        {
            var certificate = new Certificate
            {
                CertificateNumber = await GenerateUniqueCertificateNumberAsync(normalizedCertificatePrefix, reservedCertificateNumbers),
                PublicId = await GenerateUniquePublicIdAsync(reservedPublicIds),
                VerificationCode = await GenerateUniqueVerificationCodeAsync(reservedVerificationCodes),
                RegistrationId = registration.RegistrationId,
                BatchId = registration.BatchId,
                BatchCode = registration.Batch?.BatchCode,
                TraineeName = registration.FullNameArabic ?? registration.FullName,
                TraineeNameArabic = registration.FullNameArabic ?? registration.FullName,
                TraineeNameEnglish = registration.FullNameEnglish ?? registration.FullName,
                TraineeGender = CertificateDesignService.NormalizeGender(registration.Gender),
                CourseName = registration.Course?.CourseNameArabic ?? registration.Course?.CourseName ?? string.Empty,
                CourseNameEnglish = registration.Course?.CourseNameEnglish ?? registration.Course?.CourseName ?? string.Empty,
                CourseNameArabic = registration.Course?.CourseNameArabic ?? registration.Course?.CourseName ?? string.Empty,
                IssueDate = DateTime.Now,
                IssuedBy = User.Identity?.Name ?? "System",
                Status = "Valid",
                SignatureVersion = 1,
                CreatedAt = DateTime.Now
            };

            issuedCertificates.Add(certificate);
            _db.Certificates.Add(certificate);
            registration.CertificateIssued = true;
        }

        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        var issuedBy = User.Identity?.Name ?? "System";
        var certNumbers = string.Join(", ", issuedCertificates.Select(c => c.CertificateNumber));
        await _audit.LogAsync(issuedBy, "IssueBulk", "Certificate", null, null, $"Prefix: {normalizedCertificatePrefix}; Count: {issuedCertificates.Count}; Certificates: {certNumbers}", HttpContext.Connection.RemoteIpAddress?.ToString());

        foreach (var registration in registrations)
        {
            var certificate = issuedCertificates.First(c => c.RegistrationId == registration.RegistrationId);
            await NotifyCertificateIssuedAsync(registration, certificate);
        }

        TempData["Success"] = $"تم إصدار {issuedCertificates.Count} شهادة بنجاح بالبادئة {normalizedCertificatePrefix}.";
        if (blockedCount > 0)
            TempData["Warning"] = $"تم تجاهل {blockedCount} تسجيلاً لعدم اكتمال الدفعة أو القيد أو لوجود استرداد معلّق أو لعدم سداد الفاتورة بالكامل.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportSelected(int[] certificateIds)
    {
        if (!User.HasAnyPermission(AdminPermissions.IssueCertificates, AdminPermissions.ViewCertificates)) return Forbid();

        var ids = certificateIds?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<int>();
        var idList = ids.ToList();
        if (idList.Count == 0)
        {
            TempData["Error"] = "الرجاء تحديد شهادة واحدة على الأقل للتصدير.";
            return RedirectToAction(nameof(Index));
        }

        var file = await _exportService.ExportSelectedAsync(
            idList, User.AllowedCourseIds(), BuildVerificationUrl);
        if (file == null)
        {
            TempData["Error"] = "لم يتم العثور على شهادات مطابقة للتصدير.";
            return RedirectToAction(nameof(Index));
        }

        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet]
    public async Task<IActionResult> ExportFiltered(string? search, int? courseId, DateTime? issueFrom, DateTime? issueTo)
    {
        if (!User.HasAnyPermission(AdminPermissions.IssueCertificates, AdminPermissions.ViewCertificates)) return Forbid();

        var file = await _exportService.ExportFilteredAsync(
            new CertificateIndexFilter(search, courseId, issueFrom, issueTo),
            User.AllowedCourseIds(),
            BuildVerificationUrl);
        if (file == null)
        {
            TempData["Error"] = "لا توجد شهادات مطابقة للفلاتر الحالية للتصدير.";
            return RedirectToAction(nameof(Index), new { search, courseId, issueFrom, issueTo });
        }

        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>
    /// Renders the selected certificates as one print-ready PDF (one certificate per page) using
    /// the linked template design. The batch ceiling comes from
    /// <see cref="CertificateExportSettings"/> so a SuperAdmin can size it to the host's resources.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportSelectedPdf(int[] certificateIds)
    {
        if (!User.HasAnyPermission(AdminPermissions.IssueCertificates, AdminPermissions.ViewCertificates)) return Forbid();

        var ids = certificateIds?.Where(id => id > 0).Distinct().ToList() ?? new List<int>();
        if (ids.Count == 0)
        {
            TempData["Error"] = "الرجاء تحديد شهادة واحدة على الأقل للتصدير.";
            return RedirectToAction(nameof(Index));
        }

        var settings = await _exportSettings.GetAsync();
        if (ids.Count > settings.MaxCertificatesPerExport)
        {
            TempData["Error"] = $"لا يمكن تصدير أكثر من {settings.MaxCertificatesPerExport} شهادة في الملف الواحد. الرجاء تقليل التحديد.";
            return RedirectToAction(nameof(Index));
        }

        var file = await _exportService.ExportSelectedPdfAsync(
            ids, settings, User.AllowedCourseIds(), User.Identity?.Name ?? "Public", BuildVerificationUrl);
        if (file == null)
        {
            TempData["Error"] = "لم يتم العثور على شهادات مطابقة للتصدير.";
            return RedirectToAction(nameof(Index));
        }

        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>
    /// Renders every certificate matching the current list filters as one PDF, bounded by the
    /// configured batch ceiling.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ExportFilteredPdf(string? search, int? courseId, DateTime? issueFrom, DateTime? issueTo)
    {
        if (!User.HasAnyPermission(AdminPermissions.IssueCertificates, AdminPermissions.ViewCertificates)) return Forbid();

        var settings = await _exportSettings.GetAsync();
        var file = await _exportService.ExportFilteredPdfAsync(
            new CertificateIndexFilter(search, courseId, issueFrom, issueTo),
            settings,
            User.AllowedCourseIds(),
            User.Identity?.Name ?? "Public",
            BuildVerificationUrl);

        if (file == null)
        {
            TempData["Error"] = "لا توجد شهادات مطابقة للفلاتر الحالية للتصدير.";
            return RedirectToAction(nameof(Index), new { search, courseId, issueFrom, issueTo });
        }

        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>
    /// Offers the certificate PDF on the public verification page, but only when a SuperAdmin has
    /// allowed it. The signature check is the same one the page already passed, so only the holder
    /// of the signed link can download.
    /// </summary>
    [AllowAnonymous]
    [HttpGet]
    [EnableRateLimiting("public-verification")]
    public async Task<IActionResult> PublicPdf(string publicId, string? sig)
    {
        if (!IsVerifyRequestAllowed())
            return StatusCode(StatusCodes.Status429TooManyRequests);

        if (string.IsNullOrWhiteSpace(publicId) || !_certificateSecurity.VerifySignature(publicId, sig))
            return NotFound();

        var settings = await _exportSettings.GetAsync();
        if (!settings.AllowPublicDownload) return NotFound();

        var normalizedPublicId = publicId.Trim();
        var certificate = await _db.Certificates
            .AsNoTracking()
            .Include(c => c.Registration)
            .ThenInclude(r => r!.Course)
            .ThenInclude(course => course!.Partners)
            .FirstOrDefaultAsync(c => c.PublicId == normalizedPublicId);

        if (certificate == null) return NotFound();

        var file = await _exportService.ExportPdfAsync(
            new List<Certificate> { certificate },
            settings,
            "public",
            User.Identity?.Name ?? "Public",
            BuildVerificationUrl);

        return File(file.Content, file.ContentType, file.FileName);
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Verify()
    {
        ViewBag.TurnstileSiteKey = _turnstile.SiteKey;
        return View();
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("public-verification")]
    public async Task<IActionResult> Verify(string code)
    {
        if (!IsVerifyRequestAllowed())
            return BuildRateLimitedVerifyResult(code);

        if (!await _turnstile.VerifyRequestAsync(HttpContext))
            return BuildInvalidVerifyResult(code);

        var normalizedCode = NormalizeLookupCode(code);
        if (string.IsNullOrWhiteSpace(normalizedCode))
            return BuildInvalidVerifyResult(code);

        var certificate = await _db.Certificates
            .AsNoTracking()
            .Include(c => c.Registration)
            .ThenInclude(r => r!.Course)
            .ThenInclude(course => course!.Partners)
            .FirstOrDefaultAsync(c => c.CertificateNumber == normalizedCode || c.VerificationCode == normalizedCode);

        return await BuildVerifyResultAsync(certificate, code);
    }

    [AllowAnonymous]
    [HttpGet("/v/{publicId}")]
    [EnableRateLimiting("public-verification")]
    public async Task<IActionResult> PublicVerify(string publicId, string? sig)
    {
        if (!IsVerifyRequestAllowed())
            return BuildRateLimitedVerifyResult(publicId);

        if (string.IsNullOrWhiteSpace(publicId) || !_certificateSecurity.VerifySignature(publicId, sig))
            return BuildInvalidVerifyResult(publicId);

        var normalizedPublicId = publicId.Trim();
        var certificate = await _db.Certificates
            .AsNoTracking()
            .Include(c => c.Registration)
            .ThenInclude(r => r!.Course)
            .ThenInclude(course => course!.Partners)
            .FirstOrDefaultAsync(c => c.PublicId == normalizedPublicId);

        return await BuildVerifyResultAsync(certificate, normalizedPublicId);
    }

    private async Task<IActionResult> BuildVerifyResultAsync(Certificate? certificate, string? searchCode)
    {
        var model = new PublicCertificateVerificationViewModel
        {
            SearchCode = searchCode?.Trim() ?? string.Empty
        };

        if (certificate == null)
        {
            model.IsValid = false;
            model.Message = InvalidVerifyMessage;
            return View("VerifyResult", model);
        }

        SetCertificateShareImage(certificate);

        model.CertificateFound = true;
        model.IsValid = string.Equals(certificate.Status, "Valid", StringComparison.OrdinalIgnoreCase);
        model.Message = model.IsValid
            ? "تم العثور على شهادة سارية."
            : string.Equals(certificate.Status, "Revoked", StringComparison.OrdinalIgnoreCase)
                ? "تم العثور على الشهادة، لكنها ملغاة ولا يمكن اعتمادها."
                : "تم العثور على الشهادة، لكن حالتها غير معروفة. يرجى مراجعة الجهة المصدرة.";
        model.CertificateNumber = certificate.CertificateNumber;
        model.TraineeName = certificate.TraineeName;
        model.TraineeNameArabic = certificate.TraineeNameArabic ?? certificate.TraineeName;
        model.TraineeNameEnglish = certificate.TraineeNameEnglish ?? certificate.TraineeName;
        model.CourseName = certificate.CourseNameArabic;
        model.CourseNameEnglish = certificate.CourseNameEnglish;
        model.CourseNameArabic = certificate.CourseNameArabic;
        model.IssueDate = certificate.IssueDate;
        model.Status = MapCertificateStatus(certificate.Status);

        var design = await _renderService.BuildAsync(certificate, BuildVerificationUrl(certificate));
        if (design.HasDesign)
        {
            model.HasPublishedDesign = true;
            model.DesignCanvasWidth = design.CanvasWidth;
            model.DesignCanvasHeight = design.CanvasHeight;
            model.DesignBackgroundColor = design.BackgroundColor;
            model.DesignBorderColor = design.BorderColor;
            model.DesignBorderWidth = design.BorderWidth;
            model.DesignBorderRadius = design.BorderRadius;
            model.DesignBackgroundImageUrl = design.BackgroundImageUrl;
            model.DesignElements = design.Elements.ToList();
        }

        // Public PDF download is opt-in per deployment; expose the signed link only when enabled.
        var exportSettings = await _exportSettings.GetAsync();
        if (exportSettings.AllowPublicDownload && !string.IsNullOrWhiteSpace(certificate.PublicId))
        {
            model.AllowPublicDownload = true;
            var signature = _certificateSecurity.ComputeSignature(certificate.PublicId);
            model.PublicPdfUrl = Url.Action(nameof(PublicPdf), new
            {
                publicId = certificate.PublicId,
                sig = signature
            });
        }

        return View("VerifyResult", model);
    }

    private IActionResult BuildInvalidVerifyResult(string? searchCode)
    {
        var model = new PublicCertificateVerificationViewModel
        {
            IsValid = false,
            SearchCode = searchCode?.Trim() ?? string.Empty,
            Message = InvalidVerifyMessage
        };

        return View("VerifyResult", model);
    }

    private IActionResult BuildRateLimitedVerifyResult(string? searchCode)
    {
        Response.StatusCode = StatusCodes.Status429TooManyRequests;
        var model = new PublicCertificateVerificationViewModel
        {
            IsValid = false,
            SearchCode = searchCode?.Trim() ?? string.Empty,
            Message = "تم تجاوز عدد المحاولات المسموح بها. حاول مرة أخرى لاحقاً."
        };

        return View("VerifyResult", model);
    }

    /// <summary>
    /// Announces a freshly issued certificate over WhatsApp with its public verification link —
    /// only when the operator left the certificate event switched on. Queued, never sent inline.
    /// </summary>
    private async Task NotifyCertificateIssuedAsync(Registration registration, Certificate certificate)
    {
        try
        {
            if (!await _whatsApp.IsEventEnabledAsync(WhatsAppEvent.CertificateIssued)) return;

            var courseName = registration.Course?.CourseNameArabic
                ?? registration.Course?.CourseName
                ?? certificate.CourseName;

            var message = WhatsAppLinkBuilder.BuildCertificateMessage(
                InstitutionName,
                registration.FullName,
                courseName,
                certificate.CertificateNumber,
                BuildVerificationUrl(certificate));

            await _notify.SendAsync(
                registration.FullName,
                registration.Phone,
                registration.Email,
                "CertificateIssued",
                message,
                "WhatsApp",
                "Certificate",
                certificate.CertificateId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not queue the WhatsApp certificate notice for {CertificateId}", certificate.CertificateId);
        }
    }

    private string BuildVerificationUrl(Certificate certificate)
        => _certificateSecurity.BuildVerificationUrl(certificate.PublicId, GetPublicBaseUrl());

    /// <summary>
    /// Points the social preview at this certificate's share card and fills the description with
    /// the trainee/course summary, so a shared certificate link previews as the certificate itself.
    /// </summary>
    private void SetCertificateShareImage(Certificate certificate)
    {
        if (string.IsNullOrWhiteSpace(certificate.PublicId)) return;

        var signature = _certificateSecurity.ComputeSignature(certificate.PublicId);
        var baseUrl = GetPublicBaseUrl().TrimEnd('/');
        ViewData["OgImage"] = $"{baseUrl}/share/certificate/{Uri.EscapeDataString(certificate.PublicId)}.png?sig={Uri.EscapeDataString(signature)}";

        var trainee = certificate.TraineeNameArabic ?? certificate.TraineeName;
        var course = certificate.CourseNameArabic ?? certificate.CourseName;
        ViewData["OgTitle"] = $"شهادة {trainee} - {course}";
        if (!string.IsNullOrWhiteSpace(trainee) || !string.IsNullOrWhiteSpace(course))
            ViewData["OgDescription"] = $"شهادة صادرة عن {course} للمتدرب {trainee} — رقم {certificate.CertificateNumber}.";
    }

    /// <summary>
    /// Serves the verification QR as a PNG. Used by the certificate list and by the old-system
    /// import report so the QR can be downloaded or embedded anywhere without a data URI.
    /// </summary>
    [AllowAnonymous]
    [HttpGet]
    [EnableRateLimiting("public-verification")]
    public async Task<IActionResult> QrImage(string publicId, string? sig, int size = 8)
    {
        if (!IsVerifyRequestAllowed())
            return StatusCode(StatusCodes.Status429TooManyRequests);

        if (string.IsNullOrWhiteSpace(publicId) || !_certificateSecurity.VerifySignature(publicId, sig))
            return NotFound();

        var exists = await _db.Certificates.AsNoTracking().AnyAsync(c => c.PublicId == publicId.Trim());
        if (!exists) return NotFound();

        var url = _certificateSecurity.BuildVerificationUrl(publicId.Trim(), GetPublicBaseUrl());
        return File(_qrService.BuildPng(url, size), "image/png");
    }

    private string GetPublicBaseUrl()
    {
        var configured = _configuration["PUBLIC_BASE_URL"] ?? _configuration["CertificateSecurity:PublicBaseUrl"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim();

        return $"{Request.Scheme}://{Request.Host}";
    }

    private bool IsVerifyRequestAllowed() => _verifyGuard.IsAllowed(HttpContext);


    private async Task<string> GenerateUniqueCertificateNumberAsync(string certificatePrefix, HashSet<string>? reservedValues = null)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var value = _certificateSecurity.GenerateCertificateNumber(certificatePrefix);
            if (reservedValues != null && reservedValues.Contains(value))
                continue;

            var exists = await _db.Certificates.AnyAsync(c => c.CertificateNumber == value);
            if (exists) continue;

            reservedValues?.Add(value);
            return value;
        }

        throw new InvalidOperationException("تعذر توليد رقم شهادة فريد.");
    }

    private async Task<string> GenerateUniquePublicIdAsync(HashSet<string>? reservedValues = null)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var value = _certificateSecurity.GeneratePublicId();
            if (reservedValues != null && reservedValues.Contains(value))
                continue;

            var exists = await _db.Certificates.AnyAsync(c => c.PublicId == value);
            if (exists) continue;

            reservedValues?.Add(value);
            return value;
        }

        throw new InvalidOperationException("تعذر توليد معرف عام فريد.");
    }

    private async Task<string> GenerateUniqueVerificationCodeAsync(HashSet<string>? reservedValues = null)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var value = _certificateSecurity.GenerateVerificationCode();
            if (reservedValues != null && reservedValues.Contains(value))
                continue;

            var exists = await _db.Certificates.AnyAsync(c => c.VerificationCode == value);
            if (exists) continue;

            reservedValues?.Add(value);
            return value;
        }

        throw new InvalidOperationException("تعذر توليد رمز تحقق فريد.");
    }

    private static string NormalizeLookupCode(string? value)
        => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string MapCertificateStatus(string? status) => ExcelLabels.CertificateStatus(status);

}
