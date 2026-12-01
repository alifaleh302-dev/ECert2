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
