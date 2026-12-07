using System.Data;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Brings legacy databases to the guest-application schema before any EF query loads
/// <see cref="Application"/> (which now selects the identity columns). Fresh databases get the
/// same shape from the EF migration, so every operation here is idempotent.
/// </summary>
public class GuestApplicationSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public GuestApplicationSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        if (!await TableExistsAsync("Applications")) return;

        await EnsureStudentIdNullableAsync();

        await EnsureColumnAsync("Applications", "IdentityStatus",
            "VARCHAR(20) NOT NULL DEFAULT 'Unresolved'");
        await EnsureColumnAsync("Applications", "IdentityResolvedAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("Applications", "IdentityResolvedBy", "VARCHAR(100) NULL");
        await EnsureColumnAsync("Applications", "IdentityResolutionNote", "VARCHAR(500) NULL");
        await EnsureColumnAsync("Applications", "SubmittedDataUpdatedAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("Applications", "DeletedAt", "DATETIME(6) NULL");
        await EnsureColumnAsync("Applications", "DeletedBy", "VARCHAR(100) NULL");
        await EnsureColumnAsync("Applications", "DeleteReason", "VARCHAR(500) NULL");

        await _db.Database.ExecuteSqlRawAsync(
            "UPDATE `Applications` SET `IdentityStatus` = 'Linked' " +
            "WHERE `StudentId` IS NOT NULL AND `IdentityStatus` = 'Unresolved';");
        await _db.Database.ExecuteSqlRawAsync(
            "UPDATE `Applications` SET `IdentityStatus` = 'Unresolved' " +
            "WHERE `StudentId` IS NULL AND (`IdentityStatus` IS NULL OR `IdentityStatus` = '');");

        // The intake stage "Submitted" was removed: every new or legacy application starts
        // directly under review. Correction requests are retired with the guest edit flow.
        if (await ColumnExistsAsync("Applications", "Stage"))
        {
            await _db.Database.ExecuteSqlRawAsync(
                "UPDATE `Applications` SET `Stage` = 'UnderReview' " +
                "WHERE `Stage` IN ('Submitted', 'CorrectionRequested');");
        }

        await _db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS `ApplicationPhoneVerifications` (
                `ApplicationPhoneVerificationId` INT NOT NULL AUTO_INCREMENT,
                `ApplicationId` INT NULL,
                `Purpose` VARCHAR(20) NOT NULL,
                `Channel` VARCHAR(20) NOT NULL,
                `Destination` VARCHAR(30) NOT NULL,
                `CodeHash` VARCHAR(128) NOT NULL,
                `ExpiresAt` DATETIME(6) NOT NULL,
                `Attempts` INT NOT NULL DEFAULT 0,
                `ConsumedAt` DATETIME(6) NULL,
                `VerifiedAt` DATETIME(6) NULL,
                `CreatedAt` DATETIME(6) NOT NULL,
                `ClientAddress` VARCHAR(60) NULL,
                PRIMARY KEY (`ApplicationPhoneVerificationId`),
                KEY `IX_ApplicationPhoneVerifications_ApplicationId_Purpose` (`ApplicationId`, `Purpose`),
                KEY `IX_ApplicationPhoneVerifications_Destination_Purpose_CreatedAt` (`Destination`, `Purpose`, `CreatedAt`),
                KEY `IX_ApplicationPhoneVerifications_ExpiresAt` (`ExpiresAt`),
                CONSTRAINT `FK_ApplicationPhoneVerifications_Applications_ApplicationId`
                    FOREIGN KEY (`ApplicationId`) REFERENCES `Applications` (`ApplicationId`) ON DELETE SET NULL
            ) CHARACTER SET utf8mb4;
            """);

        await _db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS `GuestApplicationAccessTokens` (
                `GuestApplicationAccessTokenId` INT NOT NULL AUTO_INCREMENT,
                `ApplicationId` INT NOT NULL,
                `TokenHash` VARCHAR(64) NOT NULL,
                `CreatedAt` DATETIME(6) NOT NULL,
                `ExpiresAt` DATETIME(6) NOT NULL,
                `RevokedAt` DATETIME(6) NULL,
                `RevokedReason` VARCHAR(120) NULL,
                `LastUsedAt` DATETIME(6) NULL,
                `UseCount` INT NOT NULL DEFAULT 0,
                PRIMARY KEY (`GuestApplicationAccessTokenId`),
                UNIQUE KEY `IX_GuestApplicationAccessTokens_TokenHash` (`TokenHash`),
                KEY `IX_GuestApplicationAccessTokens_ApplicationId_RevokedAt` (`ApplicationId`, `RevokedAt`),
                CONSTRAINT `FK_GuestApplicationAccessTokens_Applications_ApplicationId`
                    FOREIGN KEY (`ApplicationId`) REFERENCES `Applications` (`ApplicationId`) ON DELETE RESTRICT
            ) CHARACTER SET utf8mb4;
            """);

        await EnsureIndexAsync("Applications", "IX_Applications_IdentityStatus_SubmittedAt",
            "`IdentityStatus`, `SubmittedAt`");
        await EnsureIndexAsync("Applications", "IX_Applications_SubmittedEmail", "`SubmittedEmail`");
        await EnsureIndexAsync("Applications", "IX_Applications_SubmittedPhone", "`SubmittedPhone`");
        await EnsureIndexAsync("Applications", "IX_Applications_DeletedAt", "`DeletedAt`");
    }

    private async Task EnsureStudentIdNullableAsync()
    {
        if (!await ColumnExistsAsync("Applications", "StudentId")) return;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Applications' AND COLUMN_NAME = 'StudentId';
                """;
            var nullable = Convert.ToString(await command.ExecuteScalarAsync());
            if (!string.Equals(nullable, "YES", StringComparison.OrdinalIgnoreCase))
            {
                await _db.Database.ExecuteSqlRawAsync(
                    "ALTER TABLE `Applications` MODIFY COLUMN `StudentId` INT NULL;");
            }
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task EnsureColumnAsync(string table, string column, string definition)
    {
        if (await ColumnExistsAsync(table, column)) return;
        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition};");
    }

    private async Task EnsureIndexAsync(string table, string indexName, string columnsSql)
    {
        if (await IndexExistsAsync(table, indexName)) return;
        await _db.Database.ExecuteSqlRawAsync($"CREATE INDEX `{indexName}` ON `{table}` ({columnsSql});");
    }

    private async Task<bool> TableExistsAsync(string table)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table;
                """;
            AddParameter(command, "@table", table);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column;
                """;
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
            command.CommandText = """
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @index;
                """;
            AddParameter(command, "@table", table);
            AddParameter(command, "@index", indexName);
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
