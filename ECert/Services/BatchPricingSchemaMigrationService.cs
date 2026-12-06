using System.Data;
using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Moves pricing, optional fees and instructors from the catalogue row to the batch row. The
/// migration is additive and idempotent: existing batches inherit the course price/discount, every
/// batch receives the course's certificate fee and instructor list, then the legacy course links
/// are dropped.
/// </summary>
public sealed class BatchPricingSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public BatchPricingSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        if (!await TableExistsAsync("CourseBatches")) return;

        // Legacy course columns stay in old databases but are no longer written by the model.
        if (await TableExistsAsync("Courses"))
        {
            if (await ColumnExistsAsync("Courses", "InstructorId"))
                await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `Courses` MODIFY COLUMN `InstructorId` INT NULL;");
            if (await ColumnExistsAsync("Courses", "Price"))
                await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `Courses` MODIFY COLUMN `Price` DECIMAL(18,2) NOT NULL DEFAULT 0;");
            if (await ColumnExistsAsync("Courses", "DiscountType"))
                await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `Courses` MODIFY COLUMN `DiscountType` VARCHAR(20) NULL;");
            if (await ColumnExistsAsync("Courses", "DiscountValue"))
                await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `Courses` MODIFY COLUMN `DiscountValue` DECIMAL(18,2) NOT NULL DEFAULT 0;");
        }

        await EnsureColumnAsync("CourseBatches", "Price", "DECIMAL(18,2) NOT NULL DEFAULT 0");
        await EnsureColumnAsync("CourseBatches", "DiscountType", "VARCHAR(20) NULL");
        await EnsureColumnAsync("CourseBatches", "DiscountValue", "DECIMAL(18,2) NOT NULL DEFAULT 0");

        if (await ColumnExistsAsync("CourseBatches", "PriceOverride"))
        {
            await _db.Database.ExecuteSqlRawAsync(@"
UPDATE `CourseBatches` b
INNER JOIN `Courses` c ON c.`CourseId` = b.`CourseId`
SET b.`Price` = COALESCE(NULLIF(b.`PriceOverride`, 0), c.`Price`),
    b.`DiscountType` = CASE WHEN b.`PriceOverride` IS NULL OR b.`PriceOverride` = 0 THEN c.`DiscountType` ELSE NULL END,
    b.`DiscountValue` = CASE WHEN b.`PriceOverride` IS NULL OR b.`PriceOverride` = 0 THEN c.`DiscountValue` ELSE 0 END
WHERE b.`Price` = 0;");
        }

        await MoveFeesToBatchesAsync();
        await MoveInstructorsToBatchesAsync();
        await EnsureBatchForeignKeysAsync();
    }

    private async Task EnsureBatchForeignKeysAsync()
    {
        if (await TableExistsAsync("CourseFees") && await ColumnExistsAsync("CourseFees", "BatchId"))
            await AddForeignKeyIfMissingAsync("CourseFees", "FK_CourseFees_CourseBatches_BatchId",
                "FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE CASCADE");

        if (await TableExistsAsync("CourseInstructors") && await ColumnExistsAsync("CourseInstructors", "BatchId"))
            await AddForeignKeyIfMissingAsync("CourseInstructors", "FK_CourseInstructors_CourseBatches_BatchId",
                "FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE CASCADE");
    }

    private async Task MoveFeesToBatchesAsync()
    {
        if (!await TableExistsAsync("CourseFees") || !await ColumnExistsAsync("CourseFees", "CourseId"))
            return;

        await EnsureColumnAsync("CourseFees", "BatchId", "INT NULL");

        // Point each legacy fee at the course's first batch, then copy it to every other batch.
        await _db.Database.ExecuteSqlRawAsync(@"
UPDATE `CourseFees` f
INNER JOIN (
    SELECT `CourseId`, MIN(`BatchId`) AS `BatchId`
    FROM `CourseBatches`
    GROUP BY `CourseId`
) first_batch ON first_batch.`CourseId` = f.`CourseId`
SET f.`BatchId` = first_batch.`BatchId`
WHERE f.`BatchId` IS NULL;");

        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `CourseFees` (`BatchId`, `CourseId`, `Name`, `FeeType`, `Description`, `Amount`, `IsOptional`, `IsActive`, `SortOrder`, `CreatedAt`)
SELECT b.`BatchId`, f.`CourseId`, f.`Name`, f.`FeeType`, f.`Description`, f.`Amount`, f.`IsOptional`, f.`IsActive`, f.`SortOrder`, f.`CreatedAt`
FROM `CourseFees` f
INNER JOIN `CourseBatches` b ON b.`CourseId` = f.`CourseId`
LEFT JOIN `CourseFees` existing
    ON existing.`BatchId` = b.`BatchId`
   AND existing.`FeeType` = f.`FeeType`
   AND existing.`Name` = f.`Name`
WHERE f.`BatchId` = b.`BatchId`
  AND existing.`CourseFeeId` IS NULL;");

        await DropForeignKeyAsync("CourseFees", "FK_CourseFees_Courses_CourseId");
        await DropIndexesForColumnAsync("CourseFees", "CourseId");
        await _db.Database.ExecuteSqlRawAsync("DELETE FROM `CourseFees` WHERE `BatchId` IS NULL;");
        await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `CourseFees` DROP COLUMN `CourseId`;");
        await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `CourseFees` MODIFY COLUMN `BatchId` INT NOT NULL;");
        await AddForeignKeyIfMissingAsync("CourseFees", "FK_CourseFees_CourseBatches_BatchId",
            "FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE CASCADE");
    }

    private async Task MoveInstructorsToBatchesAsync()
    {
        if (!await TableExistsAsync("CourseInstructors") ||
            !await ColumnExistsAsync("CourseInstructors", "CourseId"))
            return;

        await EnsureColumnAsync("CourseInstructors", "BatchId", "INT NULL");

        await _db.Database.ExecuteSqlRawAsync(@"
UPDATE `CourseInstructors` ci
INNER JOIN (
    SELECT `CourseId`, MIN(`BatchId`) AS `BatchId`
    FROM `CourseBatches`
    GROUP BY `CourseId`
) first_batch ON first_batch.`CourseId` = ci.`CourseId`
SET ci.`BatchId` = first_batch.`BatchId`
WHERE ci.`BatchId` IS NULL;");

        await DropForeignKeyAsync("CourseInstructors", "FK_CourseInstructors_Courses_CourseId");
        await DropIndexesForColumnAsync("CourseInstructors", "CourseId");

        // Copy each legacy assignment to every batch of the course.
        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `CourseInstructors` (`BatchId`, `CourseId`, `InstructorId`, `SortOrder`)
SELECT b.`BatchId`, ci.`CourseId`, ci.`InstructorId`, ci.`SortOrder`
FROM `CourseInstructors` ci
INNER JOIN `CourseBatches` first_batch ON first_batch.`BatchId` = ci.`BatchId`
INNER JOIN `CourseBatches` b ON b.`CourseId` = first_batch.`CourseId`
LEFT JOIN `CourseInstructors` existing
    ON existing.`BatchId` = b.`BatchId`
   AND existing.`InstructorId` = ci.`InstructorId`
WHERE existing.`CourseInstructorId` IS NULL;");

        await _db.Database.ExecuteSqlRawAsync("DELETE FROM `CourseInstructors` WHERE `BatchId` IS NULL;");
        await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `CourseInstructors` DROP COLUMN `CourseId`;");
        await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `CourseInstructors` MODIFY COLUMN `BatchId` INT NOT NULL;");
        await AddForeignKeyIfMissingAsync("CourseInstructors", "FK_CourseInstructors_CourseBatches_BatchId",
            "FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE CASCADE");
        await AddIndexIfMissingAsync("CourseInstructors", "UX_CourseInstructors_BatchId_InstructorId",
            "UNIQUE KEY `UX_CourseInstructors_BatchId_InstructorId` (`BatchId`, `InstructorId`)");
        await AddIndexIfMissingAsync("CourseInstructors", "IX_CourseInstructors_BatchId_SortOrder",
            "KEY `IX_CourseInstructors_BatchId_SortOrder` (`BatchId`, `SortOrder`)");
    }

    private async Task EnsureColumnAsync(string table, string column, string definition)
    {
        if (!await ColumnExistsAsync(table, column))
            await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition};");
    }

    private async Task AddForeignKeyIfMissingAsync(string table, string constraintName, string definition)
    {
        if (await ConstraintExistsAsync(table, constraintName)) return;
        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD CONSTRAINT `{constraintName}` {definition};");
    }

    private async Task AddIndexIfMissingAsync(string table, string indexName, string definition)
    {
        if (await IndexExistsAsync(table, indexName)) return;
        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD {definition};");
    }

    private async Task DropForeignKeyAsync(string table, string constraintName)
    {
        if (!await ConstraintExistsAsync(table, constraintName)) return;
        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` DROP FOREIGN KEY `{constraintName}`;");
    }

    private async Task DropIndexAsync(string table, string indexName)
    {
        if (!await IndexExistsAsync(table, indexName)) return;
        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` DROP INDEX `{indexName}`;");
    }

    private async Task DropIndexesForColumnAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        var names = new List<string>();
        try
        {
            if (shouldClose) await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"SELECT DISTINCT INDEX_NAME FROM INFORMATION_SCHEMA.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column AND INDEX_NAME <> 'PRIMARY'";
            Add(command, "@table", table);
            Add(command, "@column", column);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open) await connection.CloseAsync();
        }

        foreach (var name in names)
            await DropIndexAsync(table, name);
    }

    private async Task<bool> TableExistsAsync(string table) => await ScalarExistsAsync(
        "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table", table);

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        try
        {
            if (shouldClose) await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column";
            Add(command, "@table", table);
            Add(command, "@column", column);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open) await connection.CloseAsync();
        }
    }

    private async Task<bool> ConstraintExistsAsync(string table, string name) => await ScalarExistsAsync(
        "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND CONSTRAINT_NAME = @name",
        table, name);

    private async Task<bool> IndexExistsAsync(string table, string name) => await ScalarExistsAsync(
        "SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @name",
        table, name);

    private async Task<bool> ScalarExistsAsync(string sql, string table, string? name = null)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        try
        {
            if (shouldClose) await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            Add(command, "@table", table);
            if (name is not null) Add(command, "@name", name);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open) await connection.CloseAsync();
        }
    }

    private static void Add(System.Data.Common.DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
