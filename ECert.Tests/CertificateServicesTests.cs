using System.Net;
using ClosedXML.Excel;
using ECert.Models;
using ECert.Services;
using ECert.Services.Excel;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Focused coverage for the certificate query and export services extracted from the controller:
/// the list filters, the issue-screen eligibility projection, the export file shapes, and the
/// controller wiring that must keep the list and export result sets identical.
/// </summary>
[Collection(AppCollection.Name)]
public class CertificateServicesTests
{
    private readonly AppFixture _fixture;

    public CertificateServicesTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Query_service_applies_search_course_date_and_scope_filters()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة شهادات"));
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة شهادات أخرى"));
        var marker = UniqueName("CERTQUERY");
        var issueDate = DateTime.Today.AddDays(-2);
        var seeded = await SeedCertificateAsync(courseId, $"{marker} First", issueDate);
        var other = await SeedCertificateAsync(otherCourseId, UniqueName("CERTOTHER"), DateTime.Today.AddDays(-1));

        using var scope = _fixture.Factory.Services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<CertificateQueryService>();

        var bySearch = await query.GetIndexAsync(
            new CertificateIndexFilter(marker, null, null, null), null);
        Assert.Contains(bySearch.Certificates, c => c.CertificateId == seeded.CertificateId);
        Assert.DoesNotContain(bySearch.Certificates, c => c.CertificateId == other.CertificateId);

        var byCourse = await query.GetIndexAsync(
            new CertificateIndexFilter(null, courseId, null, null), null);
        Assert.Single(byCourse.Certificates);
        Assert.Equal(seeded.CertificateId, byCourse.Certificates[0].CertificateId);

        var byDate = await query.GetIndexAsync(
            new CertificateIndexFilter(null, courseId, issueDate.Date, issueDate.Date), null);
        Assert.Single(byDate.Certificates);
        Assert.Equal(seeded.CertificateId, byDate.Certificates[0].CertificateId);

        var outOfScope = await query.GetIndexAsync(
            new CertificateIndexFilter(marker, null, null, null), new[] { otherCourseId });
        Assert.Empty(outOfScope.Certificates);
        Assert.DoesNotContain(outOfScope.Courses, c => c.CourseId == courseId);

        var unrestrictedCourses = await query.GetIndexAsync(
            new CertificateIndexFilter(null, null, null, null), null);
        Assert.Contains(unrestrictedCourses.Courses, c => c.CourseId == courseId);
        Assert.Contains(unrestrictedCourses.Courses, c => c.CourseId == otherCourseId);
    }

    [Fact]
    public async Task Query_service_returns_only_eligible_issue_candidates()
    {
        var eligibleCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة مؤهلة"));
        var blockedCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة غير مؤهلة"));
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var eligibleCourse = await db.Courses.FirstAsync(c => c.CourseId == eligibleCourseId);
            eligibleCourse.Status = "Published";
            await TestAppFactory.EnsureBatchAsync(db, eligibleCourseId, 0m, status: BatchStatuses.Completed);

            var blockedCourse = await db.Courses.FirstAsync(c => c.CourseId == blockedCourseId);
            blockedCourse.Status = "Published";
            await TestAppFactory.EnsureBatchAsync(db, blockedCourseId, 500m, status: BatchStatuses.Completed);

            await db.SaveChangesAsync();
            return true;
        });

        var eligible = await SeedRegistrationAsync(eligibleCourseId, UniqueName("متدرب مؤهل"));
        var blocked = await SeedRegistrationAsync(blockedCourseId, UniqueName("متدرب غير مؤهل"));

        using var scope = _fixture.Factory.Services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<CertificateQueryService>();

        var eligibleRead = await query.GetIssueAsync(
            new CertificateIssueFilter(eligibleCourseId, null, null, null), new[] { eligibleCourseId });
        Assert.Single(eligibleRead.EligibleRegistrations);
        Assert.Equal(eligible, eligibleRead.EligibleRegistrations[0].RegistrationId);
        Assert.Contains(eligibleRead.Courses, c => c.CourseId == eligibleCourseId);

        var blockedRead = await query.GetIssueAsync(
            new CertificateIssueFilter(blockedCourseId, null, null, null), new[] { blockedCourseId });
        Assert.Empty(blockedRead.EligibleRegistrations);

        var candidates = await query.GetIssueCandidatesAsync(new[] { eligible, blocked }, null);
        Assert.Equal(2, candidates.Count);

        var (eligibleCandidates, blockedCount) = await query.EvaluateEligibilityAsync(candidates);
        Assert.Single(eligibleCandidates);
        Assert.Equal(eligible, eligibleCandidates[0].RegistrationId);
        Assert.Equal(1, blockedCount);
    }

    [Fact]
    public async Task Export_service_builds_selected_and_filtered_excel_with_the_same_rows()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تصدير خدمة"));
        var marker = UniqueName("CERTXLS");
        var first = await SeedCertificateAsync(courseId, $"{marker} First", DateTime.Today.AddDays(-2));
        var second = await SeedCertificateAsync(courseId, $"{marker} Second", DateTime.Today.AddDays(-1));

        using var scope = _fixture.Factory.Services.CreateScope();
        var export = scope.ServiceProvider.GetRequiredService<CertificateExportService>();

        var selected = await export.ExportSelectedAsync(
            new[] { first.CertificateId, second.CertificateId }, null, VerificationUrl);
        Assert.NotNull(selected);
        Assert.Equal(ExcelExport.ContentType, selected!.ContentType);
        Assert.StartsWith("certificates_selected_", selected.FileName);
        Assert.EndsWith(".xlsx", selected.FileName);
        Assert.Equal(2, DataRowCount(selected.Content));

        var filtered = await export.ExportFilteredAsync(
            new CertificateIndexFilter(marker, courseId, null, null), null, VerificationUrl);
        Assert.NotNull(filtered);
        Assert.StartsWith("certificates_filtered_", filtered!.FileName);
        Assert.Equal(2, DataRowCount(filtered.Content));

        var workbookNumbers = ReadCertificateNumbers(filtered.Content);
        Assert.Contains(first.CertificateNumber, workbookNumbers);
        Assert.Contains(second.CertificateNumber, workbookNumbers);
    }

    [Fact]
    public async Task Export_service_respects_scope_and_returns_null_when_nothing_matches()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تصدير نطاق"));
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة تصدير أخرى"));
        var marker = UniqueName("CERTSCOPE");
        var seeded = await SeedCertificateAsync(courseId, marker, DateTime.Today);

        using var scope = _fixture.Factory.Services.CreateScope();
        var export = scope.ServiceProvider.GetRequiredService<CertificateExportService>();

        var outOfScope = await export.ExportSelectedAsync(
            new[] { seeded.CertificateId }, new[] { otherCourseId }, VerificationUrl);
        Assert.Null(outOfScope);

        var noMatch = await export.ExportFilteredAsync(
            new CertificateIndexFilter(UniqueName("NO-MATCH"), null, null, null), null, VerificationUrl);
        Assert.Null(noMatch);
    }

    [Fact]
    public async Task Export_service_builds_filtered_pdf_bounded_by_the_configured_limit()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة PDF خدمة"));
        var marker = UniqueName("CERTPDF");
        await SeedCertificateAsync(courseId, $"{marker} First", DateTime.Today.AddDays(-1));
        await SeedCertificateAsync(courseId, $"{marker} Second", DateTime.Today);

        using var scope = _fixture.Factory.Services.CreateScope();
        var export = scope.ServiceProvider.GetRequiredService<CertificateExportService>();
        var settings = new CertificateExportSettings
        {
            CertificateExportSettingsId = CertificateExportSettings.SingletonId,
            MaxCertificatesPerExport = 1
        };

        var file = await export.ExportFilteredPdfAsync(
            new CertificateIndexFilter(marker, courseId, null, null),
            settings,
            null,
            "test-admin",
            VerificationUrl);

        Assert.NotNull(file);
        Assert.Equal("application/pdf", file!.ContentType);
        Assert.StartsWith("certificates-filtered-", file.FileName);
        Assert.EndsWith(".pdf", file.FileName);

        var content = System.Text.Encoding.Latin1.GetString(file.Content);
        Assert.StartsWith("%PDF", content);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(content, "/MediaBox"));
    }

    [Fact]
    public async Task Certificate_list_and_filtered_export_share_the_same_search()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة ربط شهادات"));
        var marker = UniqueName("CERTHTTP");
        var seeded = await SeedCertificateAsync(courseId, $"{marker} Trainee", DateTime.Today);
        var other = await SeedCertificateAsync(courseId, UniqueName("CERTHTTPOTHER"), DateTime.Today);

        var admin = await SignInAdminAsync();
        var html = await admin.GetStringAsync($"/Certificates?search={Uri.EscapeDataString(marker)}");
        Assert.Contains(seeded.CertificateNumber, html);
        Assert.DoesNotContain(other.CertificateNumber, html);

        var response = await admin.GetAsync($"/Certificates/ExportFiltered?search={Uri.EscapeDataString(marker)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExcelExport.ContentType, response.Content.Headers.ContentType?.MediaType);

        var fileName = response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? string.Empty;
        Assert.StartsWith("certificates_filtered_", fileName);

        var numbers = ReadCertificateNumbers(await response.Content.ReadAsByteArrayAsync());
        Assert.Contains(seeded.CertificateNumber, numbers);
        Assert.DoesNotContain(other.CertificateNumber, numbers);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private static string VerificationUrl(Certificate certificate)
        => $"https://verify.test/v/{certificate.PublicId}";

    private static int DataRowCount(byte[] content)
    {
        using var workbook = new XLWorkbook(new MemoryStream(content));
        var sheet = workbook.Worksheets.First();
        return sheet.RowsUsed().Count() - 1;
    }

    private static List<string> ReadCertificateNumbers(byte[] content)
    {
        using var workbook = new XLWorkbook(new MemoryStream(content));
        var sheet = workbook.Worksheets.First();
        return sheet.RowsUsed()
            .Skip(1)
            .Select(row => row.Cell(1).GetString())
            .ToList();
    }

    [Fact]
    public async Task Render_service_resolves_gender_tokens_from_the_certificate_snapshot()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة صيغة الجنس"));
        var seeded = await SeedCertificateAsync(courseId, "متدرب صيغة الجنس", DateTime.Today);

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var design = CertificateDesignService.CreateDefault("test");
            design.DesignKey = "gender-" + Guid.NewGuid().ToString("N");
            design.IsPublished = false;
            design.Elements.Clear();
            design.Elements.Add(new CertificateDesignElement
            {
                ElementType = "text",
                Content = "ال{{طالب|طالبة}}",
                X = 100,
                Y = 100,
                Width = 400,
                Height = 60,
                FontSize = 24,
                FontFamily = "Tajawal",
                FontColor = "#172033",
                FontWeight = "600",
                TextAlign = "center",
                IsVisible = true,
                SortOrder = 1,
                ZIndex = 1
            });
            db.CertificateDesigns.Add(design);
            await db.SaveChangesAsync();

            var course = await db.Courses.FirstAsync(c => c.CourseId == courseId);
            course.CertificateDesignId = design.CertificateDesignId;
            var certificate = await db.Certificates.FirstAsync(c => c.CertificateNumber == seeded.CertificateNumber);
            certificate.TraineeGender = "Female";
            await db.SaveChangesAsync();
            return true;
        });

        var certificate = await _fixture.Factory.WithDbAsync(db => db.Certificates
            .AsNoTracking()
            .Include(c => c.Registration).ThenInclude(r => r!.Course).ThenInclude(c => c!.Partners)
            .FirstAsync(c => c.CertificateNumber == seeded.CertificateNumber));

        using var scope = _fixture.Factory.Services.CreateScope();
        var render = scope.ServiceProvider.GetRequiredService<CertificateRenderService>();
        var model = await render.BuildAsync(certificate, "https://example.test/verify/" + certificate.PublicId);

        var text = Assert.Single(model.Elements, e => e.ElementType == "text");
        Assert.Equal("الطالبة", text.Content);
    }

    private async Task<SeededCertificate> SeedCertificateAsync(int courseId, string traineeName, DateTime issueDate)
    {
        var registrationId = await SeedRegistrationAsync(courseId, traineeName);
        var certificateNumber = "TST-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var publicId = "tst" + Guid.NewGuid().ToString("N")[..14];

        return await _fixture.Factory.WithDbAsync(async db =>
        {
            var certificate = new Certificate
            {
                CertificateNumber = certificateNumber,
                PublicId = publicId,
                VerificationCode = Guid.NewGuid().ToString("N")[..12],
                RegistrationId = registrationId,
                TraineeName = traineeName,
                TraineeNameArabic = traineeName,
                TraineeNameEnglish = traineeName,
                CourseName = "دورة اختبار الخدمات",
                CourseNameArabic = "دورة اختبار الخدمات",
                CourseNameEnglish = "Certificate services test",
                IssuedBy = "test-admin",
                Status = "Valid",
                Source = "New",
                IssueDate = issueDate
            };
            db.Certificates.Add(certificate);
            await db.SaveChangesAsync();
            return new SeededCertificate(certificate.CertificateId, certificateNumber);
        });
    }

    private Task<int> SeedRegistrationAsync(int courseId, string fullName)
        => _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.FirstOrDefaultAsync(b => b.CourseId == courseId);
            if (batch == null)
            {
                batch = new CourseBatch
                {
                    CourseId = courseId,
                    BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                    Status = BatchStatuses.Completed,
                    Capacity = 20,
                    StartDate = DateTime.Today.AddDays(-30),
                    EndDate = DateTime.Today.AddDays(-1),
                    CreatedAt = DateTime.Now
                };
                db.CourseBatches.Add(batch);
                await db.SaveChangesAsync();
            }

            var registration = new Registration
            {
                RequestNumber = "REG-" + Guid.NewGuid().ToString("N")[..10],
                FullName = fullName,
                FullNameArabic = fullName,
                FullNameEnglish = fullName,
                Phone = "+9677" + Guid.NewGuid().ToString("N")[..9],
                CourseId = courseId,
                BatchId = batch.BatchId,
                Status = EnrollmentStatuses.Completed,
                RegistrationDate = DateTime.Now
            };
            db.Registrations.Add(registration);
            await db.SaveChangesAsync();
            return registration.RegistrationId;
        });

    private static string UniqueName(string prefix)
        => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 13, 60)];

    private sealed record SeededCertificate(int CertificateId, string CertificateNumber);
}
