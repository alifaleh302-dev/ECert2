using ECert.Data;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Data.Common;

namespace ECert.Services;

/// <summary>
/// Creates the <c>OtpPolicy</c> table and seeds its singleton row. The migration is additive — no
/// existing table is touched — so it is safe to deploy on a live database that predates the
/// settings page, and re-running it never overwrites values an administrator already tuned.
/// </summary>
public sealed class OtpPolicySchemaMigrationService
{
    private readonly ECertDbContext _db;

    public OtpPolicySchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `OtpPolicy` (
    `OtpPolicyId` INT NOT NULL,
    `CodeLength` INT NOT NULL DEFAULT 6,
    `TtlMinutes` INT NOT NULL DEFAULT 5,
    `MaxAttempts` INT NOT NULL DEFAULT 5,
    `MaxSendsPerWindow` INT NOT NULL DEFAULT 5,
    `WindowMinutes` INT NOT NULL DEFAULT 15,
    `ResendCooldownSeconds` INT NOT NULL DEFAULT 60,
    `GuestMaxSendsPerWindow` INT NOT NULL DEFAULT 5,
    `GuestWindowMinutes` INT NOT NULL DEFAULT 15,
    `GuestMaxSendsPerHour` INT NOT NULL DEFAULT 3,
    `GuestMaxSendsPerHourPerIp` INT NOT NULL DEFAULT 0,
    `GuestOtpSendingEnabled` TINYINT(1) NOT NULL DEFAULT 1,
    `UpdatedAt` DATETIME(6) NOT NULL,
    `UpdatedBy` VARCHAR(150) NULL,
    PRIMARY KEY (`OtpPolicyId`)
) CHARACTER SET utf8mb4;");

        // Databases created before the guest limits existed keep their tuned portal values and pick
        // up the guest columns with the defaults that match the previous hard-coded behaviour.
        foreach (var (column, sql) in GuestColumnMigrations)
        {
            if (!await ColumnExistsAsync("OtpPolicy", column))
                await _db.Database.ExecuteSqlRawAsync(sql);
        }

        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `OtpPolicy`
    (`OtpPolicyId`, `CodeLength`, `TtlMinutes`, `MaxAttempts`, `MaxSendsPerWindow`,
     `WindowMinutes`, `ResendCooldownSeconds`, `GuestMaxSendsPerWindow`, `GuestWindowMinutes`,
     `GuestMaxSendsPerHour`, `GuestMaxSendsPerHourPerIp`, `GuestOtpSendingEnabled`, `UpdatedAt`)
SELECT 1, 6, 5, 5, 5, 15, 60, 5, 15, 3, 0, 1, NOW()
WHERE NOT EXISTS (SELECT 1 FROM `OtpPolicy` WHERE `OtpPolicyId` = 1);");
    }

    private static readonly (string Column, string Sql)[] GuestColumnMigrations =
    [
        ("GuestMaxSendsPerWindow", "ALTER TABLE `OtpPolicy` ADD COLUMN `GuestMaxSendsPerWindow` INT NOT NULL DEFAULT 5;"),
        ("GuestWindowMinutes", "ALTER TABLE `OtpPolicy` ADD COLUMN `GuestWindowMinutes` INT NOT NULL DEFAULT 15;"),
        ("GuestMaxSendsPerHour", "ALTER TABLE `OtpPolicy` ADD COLUMN `GuestMaxSendsPerHour` INT NOT NULL DEFAULT 3;"),
        ("GuestMaxSendsPerHourPerIp", "ALTER TABLE `OtpPolicy` ADD COLUMN `GuestMaxSendsPerHourPerIp` INT NOT NULL DEFAULT 0;"),
        ("GuestOtpSendingEnabled", "ALTER TABLE `OtpPolicy` ADD COLUMN `GuestOtpSendingEnabled` TINYINT(1) NOT NULL DEFAULT 1;")
    ];

    private async Task<bool> ColumnExistsAsync(string tableName, string columnName)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        try
        {
            if (shouldClose) await connection.OpenAsync();

            await using DbCommand command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*)
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME = @tableName
  AND COLUMN_NAME = @columnName;";

            var table = command.CreateParameter();
            table.ParameterName = "@tableName";
            table.Value = tableName;
            command.Parameters.Add(table);

            var column = command.CreateParameter();
            column.ParameterName = "@columnName";
            column.Value = columnName;
            command.Parameters.Add(column);

            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
                await connection.CloseAsync();
        }
    }
}
