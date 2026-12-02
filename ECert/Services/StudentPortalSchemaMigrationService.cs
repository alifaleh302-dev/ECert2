using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Creates the table behind the student portal's one-time codes. Additive only, so it can run on a
/// database created before the portal existed.
/// </summary>
public sealed class StudentPortalSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public StudentPortalSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await EnsureStudentMergeColumnsAsync();
        await EnsureStudentPasswordColumnsAsync();
        await EnsureStudentEmailColumnsAsync();
        await EnsureStudentProfileChangeRequestsAsync();
        await NormalizeStudentEmailsAsync();
        await EnsureStudentEmailKeyAsync();

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `StudentOtpChallenges` (
    `StudentOtpChallengeId` INT NOT NULL AUTO_INCREMENT,
    `StudentId` INT NULL,
    `Channel` VARCHAR(20) NOT NULL,
    `Purpose` VARCHAR(20) NOT NULL DEFAULT 'Login',
    `Destination` VARCHAR(160) NOT NULL,
    `CodeHash` VARCHAR(128) NOT NULL,
    `ExpiresAt` DATETIME NOT NULL,
    `Attempts` INT NOT NULL DEFAULT 0,
    `ConsumedAt` DATETIME NULL,
    `CreatedAt` DATETIME NOT NULL,
    `ClientAddress` VARCHAR(60) NULL,
    PRIMARY KEY (`StudentOtpChallengeId`),
    KEY `IX_StudentOtpChallenges_StudentId_Channel_CreatedAt` (`StudentId`, `Channel`, `CreatedAt`),
    KEY `IX_StudentOtpChallenges_ExpiresAt` (`ExpiresAt`),
    CONSTRAINT `FK_StudentOtpChallenges_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4;");

        if (!await ColumnExistsAsync("StudentOtpChallenges", "Purpose"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `StudentOtpChallenges` ADD COLUMN `Purpose` VARCHAR(20) NOT NULL DEFAULT 'Login';");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `StudentNotificationReads` (
    `StudentNotificationReadId` INT NOT NULL AUTO_INCREMENT,
    `StudentId` INT NOT NULL,
    `NotificationKey` VARCHAR(64) NOT NULL,
    `ReadAt` DATETIME(6) NOT NULL,
    PRIMARY KEY (`StudentNotificationReadId`),
    UNIQUE KEY `UX_StudentNotificationReads_StudentId_Key` (`StudentId`, `NotificationKey`),
    KEY `IX_StudentNotificationReads_StudentId_ReadAt` (`StudentId`, `ReadAt`),
    CONSTRAINT `FK_StudentNotificationReads_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `StudentRefreshTokens` (
    `StudentRefreshTokenId` INT NOT NULL AUTO_INCREMENT,
    `StudentId` INT NOT NULL,
    `TokenHash` CHAR(64) NOT NULL,
    `ExpiresAt` DATETIME(6) NOT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `RevokedAt` DATETIME(6) NULL,
    `ClientAddress` VARCHAR(60) NULL,
    `UserAgent` VARCHAR(300) NULL,
    PRIMARY KEY (`StudentRefreshTokenId`),
    UNIQUE KEY `IX_StudentRefreshTokens_TokenHash` (`TokenHash`),
    KEY `IX_StudentRefreshTokens_StudentId_ExpiresAt` (`StudentId`, `ExpiresAt`),
    CONSTRAINT `FK_StudentRefreshTokens_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4;");
    }

    private async Task EnsureStudentPasswordColumnsAsync()
    {
        if (!await ColumnExistsAsync("Students", "PasswordHash"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `PasswordHash` VARCHAR(255) NULL;");

        if (!await ColumnExistsAsync("Students", "PasswordUpdatedAt"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `PasswordUpdatedAt` DATETIME(6) NULL;");
    }

    /// <summary>Adds the duplicate-identity merge link for databases created before it existed.</summary>
    private async Task EnsureStudentMergeColumnsAsync()
    {
        if (!await ColumnExistsAsync("Students", "MergedIntoStudentId"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `MergedIntoStudentId` INT NULL;");

        if (!await ColumnExistsAsync("Students", "MergedAt"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `MergedAt` DATETIME(6) NULL;");

        if (!await IndexExistsAsync("Students", "IX_Students_MergedIntoStudentId"))
            await _db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX `IX_Students_MergedIntoStudentId` ON `Students` (`MergedIntoStudentId`);");
    }

    /// <summary>Records when a student's email was verified; null means unverified applicant data.</summary>
    private async Task EnsureStudentEmailColumnsAsync()
    {
        if (!await ColumnExistsAsync("Students", "EmailVerifiedAt"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `EmailVerifiedAt` DATETIME(6) NULL;");
    }

    private async Task EnsureStudentProfileChangeRequestsAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `StudentProfileChangeRequests` (
    `StudentProfileChangeRequestId` INT NOT NULL AUTO_INCREMENT,
    `StudentId` INT NOT NULL,
    `Kind` VARCHAR(20) NOT NULL DEFAULT 'Name',
    `RequestedFullNameArabic` VARCHAR(100) NULL,
    `RequestedFullNameEnglish` VARCHAR(100) NULL,
    `RequestedPhone` VARCHAR(30) NULL,
    `Status` VARCHAR(20) NOT NULL DEFAULT 'Pending',
    `RequestedAt` DATETIME(6) NOT NULL,
    `DecidedAt` DATETIME(6) NULL,
    `DecidedBy` VARCHAR(100) NULL,
    `DecisionNote` VARCHAR(500) NULL,
    PRIMARY KEY (`StudentProfileChangeRequestId`),
    KEY `IX_StudentProfileChangeRequests_StudentId_Status_RequestedAt` (`StudentId`, `Status`, `RequestedAt`),
    CONSTRAINT `FK_StudentProfileChangeRequests_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");
    }

    private async Task NormalizeStudentEmailsAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(
            "UPDATE `Students` SET `Email` = LOWER(TRIM(`Email`)) WHERE `Email` IS NOT NULL;");
    }

    /// <summary>
    /// Adds the generated email key and its unique index. Merged rows contribute NULL so they never
    /// block the index; legacy duplicate emails are cleaned before the index is created.
    /// </summary>
    private async Task EnsureStudentEmailKeyAsync()
    {
        if (!await ColumnExistsAsync("Students", "EmailKey"))
            await _db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Students` ADD COLUMN `EmailKey` VARCHAR(150) " +
                "GENERATED ALWAYS AS (CASE WHEN `Email` IS NULL OR `Status` = 'Merged' THEN NULL " +
                "ELSE LOWER(TRIM(`Email`)) END) STORED;");

        // A retired identity never keeps an email; clearing it also clears the generated key.
        await _db.Database.ExecuteSqlRawAsync(
            "UPDATE `Students` SET `Email` = NULL, `EmailVerifiedAt` = NULL WHERE `Status` = 'Merged';");
        await _db.Database.ExecuteSqlRawAsync(
            "UPDATE `Students` SET `Phone` = CONCAT('MERGED-', `StudentId`) " +
            "WHERE `Status` = 'Merged' AND `Phone` NOT LIKE 'MERGED-%';");

        if (await IndexExistsAsync("Students", "UX_Students_EmailKey"))
            return;

        await CleanDuplicateStudentEmailsAsync();
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                "CREATE UNIQUE INDEX `UX_Students_EmailKey` ON `Students` (`EmailKey`);");
        }
        catch (Exception)
        {
            await CleanDuplicateStudentEmailsAsync();
            try
            {
                await _db.Database.ExecuteSqlRawAsync(
                    "CREATE UNIQUE INDEX `UX_Students_EmailKey` ON `Students` (`EmailKey`);");
            }
            catch (Exception)
            {
                // A concurrent start may have created it; only rethrow if it is still missing.
                if (!await IndexExistsAsync("Students", "UX_Students_EmailKey"))
                    throw;
            }
        }
    }

    /// <summary>
    /// Keeps the lowest StudentId per normalized email and blanks the email on the rest, so the
    /// unique EmailKey index can be created over legacy data. Merged rows are excluded.
    /// </summary>
    private async Task CleanDuplicateStudentEmailsAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
UPDATE `Students` s
JOIN (
    SELECT `EmailKey`, MIN(`StudentId`) AS `KeepId`
    FROM `Students`
    WHERE `EmailKey` IS NOT NULL
    GROUP BY `EmailKey`
    HAVING COUNT(*) > 1
) d ON s.`EmailKey` = d.`EmailKey`
SET s.`Email` = NULL, s.`EmailVerifiedAt` = NULL
WHERE s.`StudentId` <> d.`KeepId`;");
    }

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column;";
            var t = command.CreateParameter(); t.ParameterName = "@table"; t.Value = table; command.Parameters.Add(t);
            var c = command.CreateParameter(); c.ParameterName = "@column"; c.Value = column; command.Parameters.Add(c);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> IndexExistsAsync(string table, string index)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @index;";
            var t = command.CreateParameter(); t.ParameterName = "@table"; t.Value = table; command.Parameters.Add(t);
            var i = command.CreateParameter(); i.ParameterName = "@index"; i.Value = index; command.Parameters.Add(i);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }
}
