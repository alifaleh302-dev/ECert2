using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>One supporting-organisation row submitted with a course form.</summary>
public sealed record CoursePartnerInput(
    string? Name,
    CourseUpload? Logo,
    CourseUpload? Signature,
    bool RemoveSignature);

/// <summary>A validation error the controller should surface on the bound form.</summary>
public sealed record CourseValidationIssue(string Field, string Message, bool ReplaceExisting = false);

public enum CourseCommandStatus
{
    Success,
    ValidationFailed,
    NotFound
}

/// <summary>
/// Result of a create/update. <see cref="FormModel"/> is the object the controller re-renders when
/// validation fails, and <see cref="Issues"/> carries the errors to add to <c>ModelState</c>.
/// </summary>
public sealed record CourseCommandResult(
    CourseCommandStatus Status,
    Course? FormModel = null,
    IReadOnlyList<CourseValidationIssue>? Issues = null)
{
    public static CourseCommandResult Success(Course course) => new(CourseCommandStatus.Success, course);

    public static CourseCommandResult NotFound() => new(CourseCommandStatus.NotFound);

    public static CourseCommandResult Invalid(
        Course formModel, string field, string message, bool replaceExisting = false)
        => new(CourseCommandStatus.ValidationFailed, formModel,
            new[] { new CourseValidationIssue(field, message, replaceExisting) });
}

public enum CourseStatusChangeStatus
{
    Success,
    NotFound,
    InvalidStatus,
    NoChange,
    InvalidTransition
}

public sealed record CourseStatusChangeResult(CourseStatusChangeStatus Status, string? Message = null);

/// <summary>
/// Write side of the course admin screens. Owns validation, image and partner artwork handling, the
/// status lifecycle, audit entries and the transaction boundaries; the controller supplies the
/// caller's name and the uploaded files so the service never touches the request.
/// </summary>
public class CourseCommandService
{
    private static readonly string[] ChangeableStatuses =
    [
        CourseStatuses.Draft, CourseStatuses.Published
    ];

    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    private readonly IWebHostEnvironment _env;

    public CourseCommandService(ECertDbContext db, AuditLogService audit, IWebHostEnvironment env)
    {
        _db = db;
        _audit = audit;
        _env = env;
    }

    public void Normalize(Course course)
    {
        course.CourseNameEnglish = course.CourseNameEnglish?.Trim() ?? string.Empty;
        course.CourseNameArabic = course.CourseNameArabic?.Trim() ?? string.Empty;
        course.CourseName = course.CourseNameArabic;
        course.SelectedInstructorIds = CourseInstructorSync.NormalizeIds(course.SelectedInstructorIds);
        if (course.SelectedInstructorIds.Count > 0)
            course.InstructorId = course.SelectedInstructorIds[0];
    }

    public async Task<IReadOnlyList<CourseValidationIssue>> ValidateInstructorsAsync(
        IReadOnlyCollection<int> instructorIds, CancellationToken ct = default)
    {
        if (instructorIds.Count == 0)
            return new[]
            {
                new CourseValidationIssue(nameof(Course.SelectedInstructorIds), "اختر مدرباً واحداً على الأقل.")
            };

        var activeCount = await _db.Instructors
            .CountAsync(i => i.IsActive && instructorIds.Contains(i.InstructorId), ct);
        if (activeCount != instructorIds.Count)
            return new[]
            {
                new CourseValidationIssue(nameof(Course.SelectedInstructorIds),
                    "بعض المدربين المحددين غير موجودين أو غير نشطين.")
            };

        return Array.Empty<CourseValidationIssue>();
    }

    public async Task<CourseCommandResult> CreateAsync(
        Course course,
        CourseUpload? image,
        IReadOnlyList<CoursePartnerInput> partnerRows,
        string userName,
        CancellationToken ct = default)
    {
        course.CreatedAt = DateTime.Now;
        var (imgPath, imgError) = await SaveImageAsync(image, ct);
        if (imgError != null)
            return CourseCommandResult.Invalid(course, string.Empty, imgError);
        if (imgPath != null) course.ImageUrl = imgPath;

        _db.Courses.Add(course);
        await _db.SaveChangesAsync(ct);

        var (partnersOk, partnerError) = await SyncCoursePartnersAsync(course, partnerRows, ct);
        if (!partnersOk)
            return CourseCommandResult.Invalid(course, string.Empty, partnerError ?? "تعذر حفظ الجهات الداعمة.");

        var (feesOk, feeError) = await SyncCertificateFeeAsync(
            course, course.CertificateFeeAmount, course.CertificateFeeName,
            course.CertificateFeeDescription, ct);
        if (!feesOk)
            return CourseCommandResult.Invalid(course, string.Empty, feeError ?? "تعذر حفظ رسوم الشهادة.");

        await CourseInstructorSync.SyncAsync(_db, course.CourseId, course.SelectedInstructorIds, ct);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(userName, "Create", "Course", course.CourseId, null,
            $"{course.CourseNameEnglish} / {course.CourseNameArabic}");
        return CourseCommandResult.Success(course);
    }

    public async Task<CourseCommandResult> UpdateAsync(
        Course course,
        CourseUpload? image,
        IReadOnlyList<CoursePartnerInput> partnerRows,
        string userName,
        CancellationToken ct = default)
    {
        var existing = await _db.Courses.FindAsync(new object?[] { course.CourseId }, ct);
        if (existing == null) return CourseCommandResult.NotFound();

        if (existing.Status != course.Status && !CourseStatuses.CanTransition(existing.Status, course.Status))
        {
            var message =
                $"لا يمكن تغيير حالة الدورة من «{CourseStatuses.Label(existing.Status)}» إلى «{CourseStatuses.Label(course.Status)}». اختر حالة مسموحة من القائمة.";
            course.Status = existing.Status;
            course.ImageUrl = existing.ImageUrl;
            return CourseCommandResult.Invalid(course, nameof(Course.Status), message, replaceExisting: true);
        }

        if (existing.Status == CourseStatuses.Published && course.Status == CourseStatuses.Draft)
        {
            var liveBatch = await _db.CourseBatches.AnyAsync(b => b.CourseId == existing.CourseId &&
                (b.Status == BatchStatuses.Open || b.Status == BatchStatuses.InProgress), ct);
            if (liveBatch)
            {
                course.Status = existing.Status;
                return CourseCommandResult.Invalid(course, nameof(Course.Status),
                    "لا يمكن تحويل الدورة إلى مسودة وفيها دفعة مفتوحة أو جارية.", replaceExisting: true);
            }
        }

        existing.CourseName = course.CourseNameArabic ?? string.Empty;
        existing.CourseNameEnglish = course.CourseNameEnglish ?? string.Empty;
        existing.CourseNameArabic = course.CourseNameArabic ?? string.Empty;
        existing.ShortDescription = course.ShortDescription;
        existing.FullDescription = course.FullDescription;
        existing.Objectives = course.Objectives;
        existing.Content = course.Content;
        existing.CategoryId = course.CategoryId;
        existing.InstructorId = course.InstructorId;
        existing.CertificateDesignId = course.CertificateDesignId;
        existing.Price = course.Price;
        existing.DiscountType = course.DiscountType;
        existing.DiscountValue = course.DiscountValue;
        existing.Status = course.Status;
        existing.IsFeatured = course.IsFeatured;
        existing.RequiresAcademicDetails = course.RequiresAcademicDetails;

        var (imgPath, imgError) = await SaveImageAsync(image, ct);
        if (imgError != null)
        {
            CopyFormOnlyFields(existing, course);
            return CourseCommandResult.Invalid(existing, string.Empty, imgError);
        }
        if (imgPath != null)
        {
            DeleteCourseImage(existing.ImageUrl);
            existing.ImageUrl = imgPath;
        }

        var (partnersOk, partnerError) = await SyncCoursePartnersAsync(existing, partnerRows, ct);
        if (!partnersOk)
        {
            CopyFormOnlyFields(existing, course);
            return CourseCommandResult.Invalid(existing, string.Empty,
                partnerError ?? "تعذر حفظ الجهات الداعمة.");
        }

        var (feesOk, feeError) = await SyncCertificateFeeAsync(
            existing, course.CertificateFeeAmount, course.CertificateFeeName,
            course.CertificateFeeDescription, ct);
        if (!feesOk)
        {
            CopyFormOnlyFields(existing, course);
            return CourseCommandResult.Invalid(existing, string.Empty, feeError ?? "تعذر حفظ رسوم الشهادة.");
        }

        await CourseInstructorSync.SyncAsync(_db, existing.CourseId, course.SelectedInstructorIds, ct);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(userName, "Update", "Course", course.CourseId, null,
            $"{course.CourseNameEnglish} / {course.CourseNameArabic}");
        return CourseCommandResult.Success(existing);
    }

    public async Task<CourseStatusChangeResult> ChangeStatusAsync(
        int id, string status, string userName, CancellationToken ct = default)
    {
        if (!ChangeableStatuses.Contains(status))
            return new CourseStatusChangeResult(CourseStatusChangeStatus.InvalidStatus);

        var course = await _db.Courses.FindAsync(new object?[] { id }, ct);
        if (course == null) return new CourseStatusChangeResult(CourseStatusChangeStatus.NotFound);

        var previous = course.Status;
        if (previous == status) return new CourseStatusChangeResult(CourseStatusChangeStatus.NoChange);

        if (!CourseStatuses.CanTransition(previous, status))
        {
            return new CourseStatusChangeResult(CourseStatusChangeStatus.InvalidTransition,
                $"لا يمكن الانتقال من «{CourseStatuses.Label(previous)}» إلى «{CourseStatuses.Label(status)}».");
        }

        if (previous == CourseStatuses.Published && status == CourseStatuses.Draft)
        {
            var liveBatch = await _db.CourseBatches.AnyAsync(b => b.CourseId == id &&
                (b.Status == BatchStatuses.Open || b.Status == BatchStatuses.InProgress), ct);
            if (liveBatch)
            {
                return new CourseStatusChangeResult(CourseStatusChangeStatus.InvalidTransition,
                    "لا يمكن تحويل الدورة إلى مسودة وفيها دفعة مفتوحة أو جارية.");
            }
        }

        course.Status = status;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(userName, "Update", "Course", id, previous, $"Status: {status}");
        return new CourseStatusChangeResult(CourseStatusChangeStatus.Success);
    }

    public async Task<bool> DeleteAsync(int id, string userName, CancellationToken ct = default)
    {
        var course = await _db.Courses.FindAsync(new object?[] { id }, ct);
        if (course == null) return false;

        if (course.IsDeleted) return true;

        course.IsDeleted = true;
        course.DeletedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(userName, "SoftDelete", "Course", id);
        return true;
    }

    private async Task<(string? Path, string? Error)> SaveImageAsync(CourseUpload? image, CancellationToken ct)
    {
        if (image == null || image.Length == 0) return (null, null);

        await using (var validationStream = image.OpenReadStream())
        {
            var (valid, error) = await ImageUploadValidator.ValidateAsync(
                validationStream, image.FileName, image.Length, ct);
            if (!valid) return (null, error);
        }

        var uploadsDir = Path.Combine(_env.WebRootPath, "uploads", "courses");
        Directory.CreateDirectory(uploadsDir);
        var fileName = $"{Guid.NewGuid()}{Path.GetExtension(image.FileName)}";
        var filePath = Path.Combine(uploadsDir, fileName);
        await using (var source = image.OpenReadStream())
        await using (var target = new FileStream(filePath, FileMode.Create))
        {
            await source.CopyToAsync(target, ct);
        }

        return ($"/uploads/courses/{fileName}", null);
    }

    private async Task<(string? Path, string? Error)> SavePartnerArtworkAsync(CourseUpload? file, CancellationToken ct)
    {
        if (file == null || file.Length == 0) return (null, null);

        await using (var validationStream = file.OpenReadStream())
        {
            var (valid, error) = await ImageUploadValidator.ValidateAsync(
                validationStream, file.FileName, file.Length, ct);
            if (!valid) return (null, error);
        }

        var uploadsDir = Path.Combine(_env.WebRootPath, "uploads", "partners");
        Directory.CreateDirectory(uploadsDir);
        var fileName = $"{Guid.NewGuid()}{Path.GetExtension(file.FileName)}";
        await using (var source = file.OpenReadStream())
        await using (var target = new FileStream(Path.Combine(uploadsDir, fileName), FileMode.Create))
        {
            await source.CopyToAsync(target, ct);
        }

        return ($"/uploads/partners/{fileName}", null);
    }

    private async Task<(bool Ok, string? Error)> SyncCoursePartnersAsync(
        Course course, IReadOnlyList<CoursePartnerInput> rows, CancellationToken ct)
    {
        var existing = await _db.CoursePartners.Where(p => p.CourseId == course.CourseId).ToListAsync(ct);
        var normalized = new List<CoursePartner>();

        for (var i = 0; i < rows.Count; i++)
        {
            var form = rows[i];
            var name = (form.Name ?? string.Empty).Trim();
            var current = existing.FirstOrDefault(p => p.SortOrder == i);
            var hasLogo = form.Logo is { Length: > 0 };
            var hasSignature = form.Signature is { Length: > 0 };
            var keepsSignature = !form.RemoveSignature && current?.SignatureUrl != null;

            if (string.IsNullOrEmpty(name) && !hasLogo && !hasSignature && !keepsSignature)
            {
                if (current != null)
                {
                    DeletePartnerArtwork(current.LogoUrl);
                    DeletePartnerArtwork(current.SignatureUrl);
                    _db.CoursePartners.Remove(current);
                }
                continue;
            }

            if (string.IsNullOrEmpty(name))
                return (false, $"يرجى إدخال اسم الجهة الداعمة رقم {i + 1} أو إزالة صفها بالكامل.");

            var row = current ?? new CoursePartner { CourseId = course.CourseId };
            row.Name = name.Length > 150 ? name[..150] : name;
            row.SortOrder = normalized.Count;

            if (hasLogo)
            {
                var (path, error) = await SavePartnerArtworkAsync(form.Logo, ct);
                if (error != null) return (false, error);
                DeletePartnerArtwork(row.LogoUrl);
                row.LogoUrl = path;
            }

            if (hasSignature)
            {
                var (path, error) = await SavePartnerArtworkAsync(form.Signature, ct);
                if (error != null) return (false, error);
                DeletePartnerArtwork(row.SignatureUrl);
                row.SignatureUrl = path;
            }
            else if (form.RemoveSignature)
            {
                DeletePartnerArtwork(row.SignatureUrl);
                row.SignatureUrl = null;
            }

            if (current == null)
                _db.CoursePartners.Add(row);
            normalized.Add(row);
        }

        foreach (var orphan in existing.Where(p => !normalized.Contains(p)).ToList())
        {
            DeletePartnerArtwork(orphan.LogoUrl);
            DeletePartnerArtwork(orphan.SignatureUrl);
            _db.CoursePartners.Remove(orphan);
        }

        return (true, null);
    }

    private async Task<(bool Ok, string? Error)> SyncCertificateFeeAsync(
        Course course, decimal amount, string? name, string? description, CancellationToken ct)
    {
        var existing = await _db.CourseFees.Where(f => f.CourseId == course.CourseId).ToListAsync(ct);
        var certificate = existing.FirstOrDefault(f => CourseFeeTypes.IsCertificate(f.FeeType));

        foreach (var other in existing.Where(f => f != certificate).ToList())
            _db.CourseFees.Remove(other);

        if (amount < 0)
            return (false, "مبلغ رسوم الشهادة لا يمكن أن يكون سالباً.");

        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var displayName = string.IsNullOrWhiteSpace(name) ? "رسوم الشهادة" : name.Trim();
        if (displayName.Length > 150)
            return (false, "اسم الرسم يتجاوز 150 حرفاً.");
        var note = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (note is { Length: > 500 })
            return (false, "وصف رسوم الشهادة يتجاوز 500 حرف.");

        if (amount == 0)
        {
            if (certificate != null)
                _db.CourseFees.Remove(certificate);
            return (true, null);
        }

        if (certificate == null)
        {
            certificate = new CourseFee { CourseId = course.CourseId };
            _db.CourseFees.Add(certificate);
        }

        certificate.Name = displayName;
        certificate.FeeType = CourseFeeTypes.Certificate;
        certificate.Description = note;
        certificate.Amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        certificate.IsOptional = true;
        certificate.IsActive = true;
        certificate.SortOrder = 0;
        return (true, null);
    }

    private static void CopyFormOnlyFields(Course existing, Course form)
    {
        existing.CertificateFeeAmount = form.CertificateFeeAmount;
        existing.CertificateFeeName = form.CertificateFeeName;
        existing.CertificateFeeDescription = form.CertificateFeeDescription;
        existing.PartnerRows = form.PartnerRows;
    }

    private void DeleteCourseImage(string? url)
    {
        if (string.IsNullOrEmpty(url)) return;

        var path = Path.Combine(_env.WebRootPath, url.TrimStart('/'));
        if (System.IO.File.Exists(path))
            System.IO.File.Delete(path);
    }

    private void DeletePartnerArtwork(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("/uploads/partners/", StringComparison.Ordinal))
            return;

        var path = Path.Combine(_env.WebRootPath, url.TrimStart('/'));
        if (System.IO.File.Exists(path))
            System.IO.File.Delete(path);
    }

    private void DeletePartnerArtwork(ICollection<CoursePartner> partners)
    {
        foreach (var partner in partners)
        {
            DeletePartnerArtwork(partner.LogoUrl);
            DeletePartnerArtwork(partner.SignatureUrl);
        }
    }
}
