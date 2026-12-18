using ECert.Data;
using Microsoft.EntityFrameworkCore;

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
    `UpdatedAt` DATETIME(6) NOT NULL,
    `UpdatedBy` VARCHAR(150) NULL,
    PRIMARY KEY (`OtpPolicyId`)
) CHARACTER SET utf8mb4;");

        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `OtpPolicy`
    (`OtpPolicyId`, `CodeLength`, `TtlMinutes`, `MaxAttempts`, `MaxSendsPerWindow`,
     `WindowMinutes`, `ResendCooldownSeconds`, `UpdatedAt`)
SELECT 1, 6, 5, 5, 5, 15, 60, NOW()
WHERE NOT EXISTS (SELECT 1 FROM `OtpPolicy` WHERE `OtpPolicyId` = 1);");
    }
}
