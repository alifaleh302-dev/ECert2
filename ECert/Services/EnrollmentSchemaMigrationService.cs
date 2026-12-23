using System.Data;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Creates and backfills the intake domain: <see cref="Student"/>, <see cref="CourseBatch"/>,
/// <see cref="Application"/> and <see cref="ApplicationFee"/>, plus the enrollment columns on
/// <c>Registrations</c>. Existing installations keep their data: every registration becomes a
/// student (matched by phone), every course gets one batch carrying its old dates and seats, and
/// every registration gets an application whose stage mirrors its old status.
/// </summary>
public sealed class EnrollmentSchemaMigrationService
{
    private readonly ECertDbContext _db;
    private readonly NumberSequenceService _numbers;
    private readonly NumberSequenceSchemaMigrationService _numberSchema;

    public EnrollmentSchemaMigrationService(
        ECertDbContext db,
        NumberSequenceService numbers,
        NumberSequenceSchemaMigrationService numberSchema)
    {
        _db = db;
        _numbers = numbers;
        _numberSchema = numberSchema;
    }

    public async Task EnsureAsync()
    {
        if (!await TableExistsAsync("Registrations"))
            return;

        await EnsureTablesAsync();
        await EnsureApplicationColumnsAsync();
        await EnsureRegistrationColumnsAsync();
        await EnsureBatchColumnsAsync();
        await EnsureStudentPasswordColumnsAsync();
        // The backfills below allocate document numbers; the counter table must exist first.
        await _numberSchema.EnsureAsync();
        await BackfillBatchesAsync();
        await BackfillStudentsAsync();
        await BackfillApplicationsAsync();
    }

    private async Task EnsureTablesAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `Students` (
    `StudentId` INT NOT NULL AUTO_INCREMENT,
    `StudentNumber` VARCHAR(30) NOT NULL,
    `FullName` VARCHAR(100) NOT NULL,
    `FullNameArabic` VARCHAR(100) NULL,
    `FullNameEnglish` VARCHAR(100) NULL,
    `Gender` VARCHAR(20) NULL,
    `Phone` VARCHAR(30) NOT NULL,
    `Email` VARCHAR(150) NULL,
    `UniversityId` INT NULL,
    `CollegeId` INT NULL,
    `AcademicSpecializationId` INT NULL,
    `AcademicLevel` VARCHAR(80) NULL,
    `UniversityNameSnapshot` VARCHAR(160) NULL,
    `CollegeNameSnapshot` VARCHAR(160) NULL,
    `SpecializationNameSnapshot` VARCHAR(160) NULL,
    `Status` VARCHAR(20) NOT NULL,
    `PasswordHash` VARCHAR(255) NULL,
    `PasswordUpdatedAt` DATETIME(6) NULL,
    `UserId` INT NULL,
    `Notes` VARCHAR(500) NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `UpdatedAt` DATETIME(6) NULL,
    PRIMARY KEY (`StudentId`),
    UNIQUE KEY `IX_Students_StudentNumber` (`StudentNumber`),
    UNIQUE KEY `IX_Students_Phone` (`Phone`),
    KEY `IX_Students_Email` (`Email`),
    KEY `IX_Students_UserId` (`UserId`),
    CONSTRAINT `FK_Students_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `Users` (`UserId`) ON DELETE SET NULL
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `CourseBatches` (
    `BatchId` INT NOT NULL AUTO_INCREMENT,
    `CourseId` INT NOT NULL,
    `BatchCode` VARCHAR(40) NOT NULL,
    `Name` VARCHAR(120) NULL,
    `StartDate` DATETIME(6) NULL,
    `EndDate` DATETIME(6) NULL,
    `Schedule` VARCHAR(200) NULL,
    `DeliveryMode` VARCHAR(20) NOT NULL,
    `Location` VARCHAR(200) NULL,
    `Capacity` INT NOT NULL,
    `PriceOverride` DECIMAL(65,30) NULL,
    `RegistrationOpenFrom` DATETIME(6) NULL,
    `RegistrationOpenTo` DATETIME(6) NULL,
    `Status` VARCHAR(20) NOT NULL,
    `SeatHoldHours` INT NOT NULL,
    `PaymentPolicy` VARCHAR(20) NOT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    PRIMARY KEY (`BatchId`),
    UNIQUE KEY `IX_CourseBatches_CourseId_BatchCode` (`CourseId`, `BatchCode`),
    KEY `IX_CourseBatches_Status` (`Status`),
    CONSTRAINT `FK_CourseBatches_Courses_CourseId` FOREIGN KEY (`CourseId`) REFERENCES `Courses` (`CourseId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `Applications` (
    `ApplicationId` INT NOT NULL AUTO_INCREMENT,
    `ApplicationNumber` VARCHAR(40) NOT NULL,
    `StudentId` INT NOT NULL,
    `BatchId` INT NOT NULL,
    `CourseId` INT NOT NULL,
    `Stage` VARCHAR(30) NOT NULL,
    `Source` VARCHAR(20) NOT NULL,
    `SubmittedAt` DATETIME(6) NOT NULL,
    `DecisionAt` DATETIME(6) NULL,
    `DecidedBy` VARCHAR(100) NULL,
    `SeatHeldUntil` DATETIME(6) NULL,
    `WaitlistedAt` DATETIME(6) NULL,
    `DecisionNote` VARCHAR(500) NULL,
    `RejectionReason` VARCHAR(500) NULL,
    `WithdrawnAt` DATETIME(6) NULL,
    `EnrollmentId` INT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    PRIMARY KEY (`ApplicationId`),
    UNIQUE KEY `IX_Applications_ApplicationNumber` (`ApplicationNumber`),
    UNIQUE KEY `IX_Applications_EnrollmentId` (`EnrollmentId`),
    KEY `IX_Applications_BatchId_Stage` (`BatchId`, `Stage`),
    KEY `IX_Applications_StudentId` (`StudentId`),
    KEY `IX_Applications_CourseId` (`CourseId`),
    CONSTRAINT `FK_Applications_Students_StudentId` FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Applications_CourseBatches_BatchId` FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Applications_Courses_CourseId` FOREIGN KEY (`CourseId`) REFERENCES `Courses` (`CourseId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Applications_Registrations_EnrollmentId` FOREIGN KEY (`EnrollmentId`) REFERENCES `Registrations` (`RegistrationId`) ON DELETE SET NULL
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ApplicationFees` (
    `ApplicationFeeId` INT NOT NULL AUTO_INCREMENT,
    `ApplicationId` INT NOT NULL,
    `CourseFeeId` INT NULL,
    `Name` VARCHAR(150) NOT NULL,
    `FeeType` VARCHAR(30) NOT NULL,
    `Description` VARCHAR(500) NULL,
    `Amount` DECIMAL(65,30) NOT NULL,
    `IsOptional` TINYINT(1) NOT NULL,
    `IsSelected` TINYINT(1) NOT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    PRIMARY KEY (`ApplicationFeeId`),
    KEY `IX_ApplicationFees_ApplicationId` (`ApplicationId`),
    KEY `IX_ApplicationFees_CourseFeeId` (`CourseFeeId`),
    CONSTRAINT `FK_ApplicationFees_Applications_ApplicationId` FOREIGN KEY (`ApplicationId`) REFERENCES `Applications` (`ApplicationId`) ON DELETE CASCADE,
    CONSTRAINT `FK_ApplicationFees_CourseFees_CourseFeeId` FOREIGN KEY (`CourseFeeId`) REFERENCES `CourseFees` (`CourseFeeId`) ON DELETE SET NULL
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");
    }

    private async Task EnsureStudentPasswordColumnsAsync()
    {
        await EnsureColumnAsync("Students", "PasswordHash", "VARCHAR(255) NULL");
        await EnsureColumnAsync("Students", "PasswordUpdatedAt", "DATETIME(6) NULL");
        // Added here too so this service's Student inserts work before the portal migration runs.
        await EnsureColumnAsync("Students", "EmailVerifiedAt", "DATETIME(6) NULL");
    }

    private async Task EnsureApplicationColumnsAsync()
    {
        await EnsureColumnAsync("Applications", "SubmittedFullNameArabic", "VARCHAR(100) NULL");
        await EnsureColumnAsync("Applications", "SubmittedFullNameEnglish", "VARCHAR(100) NULL");
        await EnsureColumnAsync("Applications", "SubmittedPhone", "VARCHAR(30) NULL");
        await EnsureColumnAsync("Applications", "SubmittedEmail", "VARCHAR(150) NULL");
        await EnsureColumnAsync("Applications", "SubmittedGender", "VARCHAR(20) NULL");
        await EnsureColumnAsync("Applications", "SubmittedUniversityName", "VARCHAR(160) NULL");
        await EnsureColumnAsync("Applications", "SubmittedCollegeName", "VARCHAR(160) NULL");
        await EnsureColumnAsync("Applications", "SubmittedSpecializationName", "VARCHAR(160) NULL");
        await EnsureColumnAsync("Applications", "SubmittedAcademicLevel", "VARCHAR(80) NULL");
        await EnsureColumnAsync("Applications", "ReusedExistingStudent", "TINYINT(1) NOT NULL DEFAULT 0");
    }

    private async Task EnsureRegistrationColumnsAsync()
    {
        await EnsureColumnAsync("Registrations", "StudentId", "INT NULL");
        await EnsureColumnAsync("Registrations", "BatchId", "INT NULL");
        await EnsureColumnAsync("Registrations", "CompletedAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("Registrations", "CompletedBy", "VARCHAR(150) NULL");
        await EnsureColumnAsync("Registrations", "CompletionNote", "VARCHAR(500) NULL");
        await EnsureColumnAsync("Registrations", "WithdrawnAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("Registrations", "WithdrawalReason", "VARCHAR(500) NULL");

        await EnsureIndexAsync("Registrations", "IX_Registrations_StudentId", "`StudentId`");
        await EnsureIndexAsync("Registrations", "IX_Registrations_BatchId_Status", "`BatchId`, `Status`");
    }

    private async Task EnsureBatchColumnsAsync()
    {
        await EnsureColumnAsync("CourseBatches", "CompletedAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("CourseBatches", "CompletedBy", "VARCHAR(150) NULL");
        await EnsureColumnAsync("CourseBatches", "RegistrationOpenDuringStudy", "TINYINT(1) NOT NULL DEFAULT 0");
    }

    /// <summary>One batch per course so existing offerings keep their dates, room and seats.</summary>
    private async Task BackfillBatchesAsync()
    {
        if (!await TableExistsAsync("Courses") || !await TableExistsAsync("CourseBatches"))
            return;

        // Read legacy course columns through SQL because the EF model no longer maps them.
        var startExpr = await ColumnExistsAsync("Courses", "StartDate") ? "c.`StartDate`" : "NULL";
        var endExpr = await ColumnExistsAsync("Courses", "EndDate") ? "c.`EndDate`" : "NULL";
        var locationExpr = await ColumnExistsAsync("Courses", "Location") ? "c.`Location`" : "NULL";
        var capacityExpr = await ColumnExistsAsync("Courses", "TotalSeats") ? "GREATEST(0, c.`TotalSeats`)" : "0";

        await _db.Database.ExecuteDdlAsync($@"
INSERT INTO `CourseBatches`
    (`CourseId`, `BatchCode`, `Name`, `StartDate`, `EndDate`, `Location`, `DeliveryMode`,
     `Capacity`, `Status`, `SeatHoldHours`, `PaymentPolicy`, `CreatedAt`)
SELECT c.`CourseId`,
       CONCAT('B-', YEAR(NOW()), '-', LPAD(c.`CourseId`, 4, '0')),
       COALESCE(NULLIF(c.`CourseNameArabic`, ''), 'الدفعة الحالية'),
       {startExpr}, {endExpr}, {locationExpr},
       CASE
           WHEN {locationExpr} IS NULL OR {locationExpr} = '' THEN 'InPerson'
           WHEN {locationExpr} LIKE '%أونلاين%' THEN 'Online'
           ELSE 'InPerson'
       END,
       {capacityExpr},
       CASE c.`Status`
           WHEN 'OpenForRegistration' THEN 'Open'
           WHEN 'Published' THEN 'Published'
           WHEN 'InProgress' THEN 'InProgress'
           WHEN 'Completed' THEN 'Completed'
           WHEN 'Archived' THEN 'Completed'
           ELSE 'Draft'
       END,
       72, 'AnyPayment',
       COALESCE(c.`CreatedAt`, NOW())
FROM `Courses` c
WHERE NOT EXISTS (SELECT 1 FROM `CourseBatches` b WHERE b.`CourseId` = c.`CourseId`);");
    }

    /// <summary>One student per distinct phone; every registration is pointed at that identity.</summary>
    private async Task BackfillStudentsAsync()
    {
        var pending = await _db.Registrations
            .Where(r => r.StudentId == null)
            .OrderBy(r => r.RegistrationDate)
            .ThenBy(r => r.RegistrationId)
            .ToListAsync();

        if (pending.Count == 0) return;

        var batches = await _db.CourseBatches
            .Select(b => new { b.BatchId, b.CourseId })
            .ToListAsync();
        var batchByCourse = batches
            .GroupBy(b => b.CourseId)
            .ToDictionary(g => g.Key, g => g.First().BatchId);

        var existingStudents = await _db.Students
            .Select(s => new { s.StudentId, s.Phone })
            .ToListAsync();
        var studentsByPhone = new Dictionary<string, int>();
        foreach (var existing in existingStudents)
            studentsByPhone.TryAdd(PhoneNumbers.Key(existing.Phone), existing.StudentId);

        foreach (var registration in pending)
        {
            var key = PhoneNumbers.Key(registration.Phone);
            if (key.Length == 0)
                key = $"#registration-{registration.RegistrationId}";

            if (!studentsByPhone.TryGetValue(key, out var studentId))
            {
                var student = new Student
                {
                    StudentNumber = await _numbers.NextStudentNumberAsync(),
                    FullName = registration.FullName,
                    FullNameArabic = registration.FullNameArabic,
                    FullNameEnglish = registration.FullNameEnglish,
                    Gender = registration.Gender,
                    Phone = PhoneNumbers.Normalize(registration.Phone)
                        ?? (string.IsNullOrWhiteSpace(registration.Phone) ? key : registration.Phone),
                    Email = registration.Email,
                    UniversityId = registration.UniversityId,
                    CollegeId = registration.CollegeId,
                    AcademicSpecializationId = registration.AcademicSpecializationId,
                    AcademicLevel = registration.AcademicLevel,
                    UniversityNameSnapshot = registration.UniversityNameSnapshot,
                    CollegeNameSnapshot = registration.CollegeNameSnapshot,
                    SpecializationNameSnapshot = registration.SpecializationNameSnapshot,
                    Status = StudentStatuses.Active,
                    CreatedAt = registration.RegistrationDate == default ? DateTime.Now : registration.RegistrationDate
                };
                _db.Students.Add(student);
                await _db.SaveChangesAsync();

                studentId = student.StudentId;
                studentsByPhone[key] = studentId;
            }

            registration.StudentId = studentId;

            if (registration.BatchId == null && batchByCourse.TryGetValue(registration.CourseId, out var batchId))
                registration.BatchId = batchId;
        }

        await _db.SaveChangesAsync();
    }

    /// <summary>An application mirroring each legacy registration, linked to its enrollment.</summary>
    private async Task BackfillApplicationsAsync()
    {
        var enrollments = await _db.Registrations
            .Where(r => r.StudentId != null && r.BatchId != null)
            .Where(r => !_db.Applications.Any(a => a.EnrollmentId == r.RegistrationId))
            .OrderBy(r => r.RegistrationDate)
            .ThenBy(r => r.RegistrationId)
            .ToListAsync();

        if (enrollments.Count == 0) return;

        foreach (var enrollment in enrollments)
        {
            _db.Applications.Add(new Application
            {
                ApplicationNumber = await _numbers.NextApplicationNumberAsync(),
                StudentId = enrollment.StudentId!.Value,
                BatchId = enrollment.BatchId!.Value,
                CourseId = enrollment.CourseId,
                Stage = MapLegacyApplicationStage(enrollment.Status),
                Source = ApplicationSources.Import,
                SubmittedAt = enrollment.RegistrationDate == default ? DateTime.Now : enrollment.RegistrationDate,
                DecisionAt = enrollment.AcceptedDate ?? enrollment.RejectedDate,
                DecidedBy = enrollment.ProcessedBy,
                RejectionReason = enrollment.RejectionReason,
                WithdrawnAt = enrollment.WithdrawnAt,
                EnrollmentId = enrollment.RegistrationId,
                CreatedAt = enrollment.RegistrationDate == default ? DateTime.Now : enrollment.RegistrationDate
            });
        }

        await _db.SaveChangesAsync();
    }

    private static string MapLegacyBatchStatus(string? courseStatus) => courseStatus switch
    {
        "OpenForRegistration" => BatchStatuses.Open,
        "Published" => BatchStatuses.Published,
        "Completed" => BatchStatuses.Completed,
        "Archived" => BatchStatuses.Completed,
        _ => BatchStatuses.Draft
    };

    private static string MapLegacyApplicationStage(string? status) => status switch
    {
        "Accepted" => ApplicationStages.Enrolled,
        "Archived" => ApplicationStages.Enrolled,
        "Rejected" => ApplicationStages.Rejected,
        _ => ApplicationStages.UnderReview
    };

    private static string NormalizePhone(string? phone) => (phone ?? string.Empty).Trim().Replace(" ", string.Empty);

    private async Task EnsureColumnAsync(string table, string column, string definition)
    {
        if (await ColumnExistsAsync(table, column))
            return;

        await _db.Database.ExecuteDdlAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition};");
    }

    private async Task EnsureIndexAsync(string table, string indexName, string columnsSql)
    {
        if (await IndexExistsAsync(table, indexName))
            return;

        await _db.Database.ExecuteDdlAsync($"CREATE INDEX `{indexName}` ON `{table}` ({columnsSql});");
    }

    private async Task<bool> TableExistsAsync(string table) =>
        await ScalarCountAsync(@"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @name;", table);

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column;";
            AddParameter(command, "@table", table);
            AddParameter(command, "@column", column);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> IndexExistsAsync(string table, string indexName)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @index;";
            AddParameter(command, "@table", table);
            AddParameter(command, "@index", indexName);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> ScalarCountAsync(string sql, string name)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameter(command, "@name", name);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
