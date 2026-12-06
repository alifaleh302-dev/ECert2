using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Creates the exemption-approval schema for databases that predate EF migrations, and backfills
/// every pre-existing registration exemption as an approved legacy row so cap usage keeps its
/// history. Every statement is idempotent, so the same service can run on a fresh database where
/// the EF migration already created the objects.
/// </summary>
public sealed class ExemptionApprovalSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public ExemptionApprovalSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await EnsureColumnAsync("CourseBatches", "ExemptionCapAmount", "DECIMAL(18,2) NULL");
        await EnsureColumnAsync("CourseBatches", "ExemptionCapUpdatedBy", "VARCHAR(150) NULL");
        await EnsureColumnAsync("CourseBatches", "ExemptionCapUpdatedAt", "DATETIME(6) NULL");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ExemptionRequests` (
    `ExemptionRequestId` INT NOT NULL AUTO_INCREMENT,
    `PublicId` VARCHAR(64) NOT NULL,
    `RegistrationId` INT NOT NULL,
    `InvoiceId` INT NULL,
    `BatchId` INT NULL,
    `Amount` DECIMAL(18,2) NOT NULL,
    `Reason` VARCHAR(500) NOT NULL,
    `Status` VARCHAR(40) NOT NULL,
    `RequestedBy` VARCHAR(150) NOT NULL,
    `RequestedByUserId` INT NULL,
    `RequestedAt` DATETIME(6) NOT NULL,
    `ReviewedBy` VARCHAR(150) NULL,
    `ReviewedByUserId` INT NULL,
    `ReviewedAt` DATETIME(6) NULL,
    `DecisionNote` VARCHAR(500) NULL,
    `AppliedAt` DATETIME(6) NULL,
    `LegacySource` VARCHAR(40) NULL,
    PRIMARY KEY (`ExemptionRequestId`),
    UNIQUE KEY `IX_ExemptionRequests_PublicId` (`PublicId`),
    KEY `IX_ExemptionRequests_InvoiceId_Status` (`InvoiceId`, `Status`),
    KEY `IX_ExemptionRequests_BatchId_Status` (`BatchId`, `Status`),
    KEY `IX_ExemptionRequests_RequestedByUserId` (`RequestedByUserId`),
    KEY `IX_ExemptionRequests_RegistrationId` (`RegistrationId`),
    CONSTRAINT `FK_ExemptionRequests_Registrations_RegistrationId`
        FOREIGN KEY (`RegistrationId`) REFERENCES `Registrations` (`RegistrationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_ExemptionRequests_Invoices_InvoiceId`
        FOREIGN KEY (`InvoiceId`) REFERENCES `Invoices` (`InvoiceId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_ExemptionRequests_CourseBatches_BatchId`
        FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE SET NULL
) CHARACTER SET utf8mb4;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `StaffTasks` (
    `StaffTaskId` INT NOT NULL AUTO_INCREMENT,
    `UserId` INT NOT NULL,
    `Type` VARCHAR(60) NOT NULL,
    `Title` VARCHAR(200) NOT NULL,
    `Body` VARCHAR(1000) NULL,
    `EntityType` VARCHAR(80) NULL,
    `EntityId` INT NULL,
    `Url` VARCHAR(500) NULL,
    `Priority` VARCHAR(20) NOT NULL,
    `Status` VARCHAR(20) NOT NULL,
    `DedupeKey` VARCHAR(160) NOT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `ReadAt` DATETIME(6) NULL,
    `ActionedAt` DATETIME(6) NULL,
    PRIMARY KEY (`StaffTaskId`),
    UNIQUE KEY `IX_StaffTasks_UserId_DedupeKey` (`UserId`, `DedupeKey`),
    KEY `IX_StaffTasks_UserId_Status_CreatedAt` (`UserId`, `Status`, `CreatedAt`),
    KEY `IX_StaffTasks_EntityType_EntityId` (`EntityType`, `EntityId`),
    CONSTRAINT `FK_StaffTasks_Users_UserId`
        FOREIGN KEY (`UserId`) REFERENCES `Users` (`UserId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4;");

        await BackfillLegacyExemptionsAsync();
    }

    /// <summary>
    /// Converts each registration-level exemption that predates the workflow into an approved
    /// legacy request. The <c>NOT EXISTS</c> guard means a registration that already has any request
    /// (legacy or new) is never counted twice on later startups: approved workflow requests also
    /// increase <c>Registration.ExemptionAmount</c>, so only registrations with no request at all
    /// are backfilled.
    /// </summary>
    private async Task BackfillLegacyExemptionsAsync()
    {
        if (!await TableExistsAsync("Registrations") || !await TableExistsAsync("Invoices"))
            return;

        var inserted = await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `ExemptionRequests`
    (`PublicId`, `RegistrationId`, `InvoiceId`, `BatchId`, `Amount`, `Reason`, `Status`,
     `RequestedBy`, `RequestedByUserId`, `RequestedAt`, `ReviewedBy`, `ReviewedByUserId`,
     `ReviewedAt`, `DecisionNote`, `AppliedAt`, `LegacySource`)
SELECT
    REPLACE(UUID(), '-', ''),
    r.`RegistrationId`,
    (SELECT i.`InvoiceId` FROM `Invoices` i
      WHERE i.`RegistrationId` = r.`RegistrationId`
      ORDER BY i.`InvoiceId` LIMIT 1),
    r.`BatchId`,
    r.`ExemptionAmount`,
    COALESCE(NULLIF(r.`ExemptionReason`, ''), 'إعفاء سابق قبل نظام الاعتماد'),
    'Approved',
    COALESCE(NULLIF(r.`ExemptionAppliedBy`, ''), 'النظام'),
    NULL,
    COALESCE(r.`ExemptionAppliedAt`, r.`RegistrationDate`, NOW(6)),
    COALESCE(NULLIF(r.`ExemptionAppliedBy`, ''), 'النظام'),
    NULL,
    COALESCE(r.`ExemptionAppliedAt`, r.`RegistrationDate`, NOW(6)),
    'ترحيل إعفاء سابق',
    COALESCE(r.`ExemptionAppliedAt`, r.`RegistrationDate`, NOW(6)),
    'Legacy'
FROM `Registrations` r
WHERE r.`ExemptionAmount` > 0
  AND NOT EXISTS (
      SELECT 1 FROM `ExemptionRequests` er
      WHERE er.`RegistrationId` = r.`RegistrationId`);");

        if (inserted > 0)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                UserName = "System",
                Action = "BackfillLegacyExemption",
                EntityType = "ExemptionRequest",
                NewValues = $"Inserted {inserted} legacy approved exemption row(s)",
                Timestamp = DateTime.Now
            });
            await _db.SaveChangesAsync();
        }
    }

    private async Task EnsureColumnAsync(string tableName, string columnName, string definitionSql)
    {
        if (await ColumnExistsAsync(tableName, columnName)) return;
        await _db.Database.ExecuteSqlRawAsync(
            $"ALTER TABLE `{tableName}` ADD COLUMN `{columnName}` {definitionSql};");
    }

    private async Task<bool> ColumnExistsAsync(string tableName, string columnName)
    {
        var connection = _db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        try
        {
            if (close) await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @tableName AND COLUMN_NAME = @columnName;";
            var tableParameter = command.CreateParameter();
            tableParameter.ParameterName = "@tableName";
            tableParameter.Value = tableName;
            command.Parameters.Add(tableParameter);
            var columnParameter = command.CreateParameter();
            columnParameter.ParameterName = "@columnName";
            columnParameter.Value = columnName;
            command.Parameters.Add(columnParameter);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (close && connection.State == System.Data.ConnectionState.Open)
                await connection.CloseAsync();
        }
    }

    private async Task<bool> TableExistsAsync(string tableName)
    {
        var connection = _db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        try
        {
            if (close) await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @tableName;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@tableName";
            parameter.Value = tableName;
            command.Parameters.Add(parameter);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (close && connection.State == System.Data.ConnectionState.Open)
                await connection.CloseAsync();
        }
    }
}
