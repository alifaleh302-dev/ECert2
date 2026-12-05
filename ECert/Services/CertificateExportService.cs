using ECert.Models;
using ECert.Services.Excel;

namespace ECert.Services;

/// <summary>A finished certificate export ready to be streamed by the controller.</summary>
public sealed record CertificateExportFile(byte[] Content, string ContentType, string FileName);

/// <summary>
/// Builds the certificate spreadsheet and PDF downloads. The query side comes from
/// <see cref="CertificateQueryService"/> and rendering from <see cref="CertificatePdfService"/>, so
/// the export always matches what the caller can see and the same print template. Callers keep the
/// permission checks and translate the null result into their own TempData message.
/// </summary>
public class CertificateExportService
{
    private readonly CertificateQueryService _query;
    private readonly CertificatePdfService _pdf;
    private readonly AuditLogService _audit;

    public CertificateExportService(
        CertificateQueryService query,
        CertificatePdfService pdf,
        AuditLogService audit)
    {
        _query = query;
        _pdf = pdf;
        _audit = audit;
    }

    public async Task<CertificateExportFile?> ExportSelectedAsync(
        IReadOnlyCollection<int> certificateIds,
        IReadOnlyCollection<int>? allowedCourseIds,
        Func<Certificate, string> verificationUrlFor,
        CancellationToken ct = default)
    {
        var certificates = await _query.GetSelectedForExportAsync(
            certificateIds, allowedCourseIds, includePartners: false, orderByCertificateId: false, ct);

        return certificates.Count == 0
            ? null
            : BuildExcel(certificates, "selected", verificationUrlFor);
    }

    public async Task<CertificateExportFile?> ExportFilteredAsync(
        CertificateIndexFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        Func<Certificate, string> verificationUrlFor,
        CancellationToken ct = default)
    {
        var certificates = await _query.GetFilteredForExportAsync(
            filter, allowedCourseIds, includePartners: false, take: null, ct);

        return certificates.Count == 0
            ? null
            : BuildExcel(certificates, "filtered", verificationUrlFor);
    }

    public async Task<CertificateExportFile?> ExportSelectedPdfAsync(
        IReadOnlyCollection<int> certificateIds,
        CertificateExportSettings settings,
        IReadOnlyCollection<int>? allowedCourseIds,
        string actor,
        Func<Certificate, string> verificationUrlFor,
        CancellationToken ct = default)
    {
        var certificates = await _query.GetSelectedForExportAsync(
            certificateIds, allowedCourseIds, includePartners: true, orderByCertificateId: true, ct);

        return certificates.Count == 0
            ? null
            : await ExportPdfAsync(certificates, settings, "selected", actor, verificationUrlFor, ct);
    }

    public async Task<CertificateExportFile?> ExportFilteredPdfAsync(
        CertificateIndexFilter filter,
        CertificateExportSettings settings,
        IReadOnlyCollection<int>? allowedCourseIds,
        string actor,
        Func<Certificate, string> verificationUrlFor,
        CancellationToken ct = default)
    {
        var certificates = await _query.GetFilteredForExportAsync(
            filter, allowedCourseIds, includePartners: true, take: settings.MaxCertificatesPerExport, ct);

        return certificates.Count == 0
            ? null
            : await ExportPdfAsync(certificates, settings, "filtered", actor, verificationUrlFor, ct);
    }

    public async Task<CertificateExportFile> ExportPdfAsync(
        IReadOnlyList<Certificate> certificates,
        CertificateExportSettings settings,
        string scope,
        string actor,
        Func<Certificate, string> verificationUrlFor,
        CancellationToken ct = default)
    {
        var bytes = await _pdf.BuildAsync(certificates, verificationUrlFor, settings);

        var prefix = string.IsNullOrWhiteSpace(settings.FileNamePrefix)
            ? "certificates"
            : settings.FileNamePrefix!.Trim();
        var fileName = $"{prefix}-{scope}-{DateTime.Now:yyyyMMdd-HHmm}.pdf";

        await _audit.LogAsync(
            actor,
            "Export",
            "Certificates",
            null,
            null,
            $"PDF export ({scope}): {certificates.Count} certificate(s)");

        return new CertificateExportFile(bytes, "application/pdf", fileName);
    }

    private static CertificateExportFile BuildExcel(
        List<Certificate> certificates,
        string scope,
        Func<Certificate, string> verificationUrlFor)
    {
        using var export = new ExcelExport("الشهادات",
            "رقم الشهادة", "اسم الطالب (العربية)", "اسم الطالب (English)", "الدورة (English)",
            "الدورة (العربية)", "تاريخ الإصدار", "الحالة", "المصدر", "المعرف العام", "رمز التحقق", "رابط QR");

        foreach (var certificate in certificates)
        {
            export.WriteRow(
                certificate.CertificateNumber,
                certificate.TraineeNameArabic ?? certificate.TraineeName,
                certificate.TraineeNameEnglish ?? certificate.TraineeName,
                certificate.CourseNameEnglish,
                certificate.CourseNameArabic,
                certificate.IssueDate.ToString("yyyy-MM-dd"),
                ExcelLabels.CertificateStatus(certificate.Status),
                string.Equals(certificate.Source, "Legacy", StringComparison.OrdinalIgnoreCase) ? "قديمة (مستوردة)" : "نظام",
                certificate.PublicId,
                certificate.VerificationCode,
                verificationUrlFor(certificate));
        }

        var (content, fileName) = export.BuildFile("certificates", scope);
        return new CertificateExportFile(content, ExcelExport.ContentType, fileName);
    }
}
