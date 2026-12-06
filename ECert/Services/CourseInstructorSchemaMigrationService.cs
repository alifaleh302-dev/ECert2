using System.Data;
using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed class CourseInstructorSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public CourseInstructorSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `CourseInstructors` (
    `CourseInstructorId` INT NOT NULL AUTO_INCREMENT,
    `BatchId` INT NOT NULL,
    `InstructorId` INT NOT NULL,
    `SortOrder` INT NOT NULL DEFAULT 0,
    PRIMARY KEY (`CourseInstructorId`),
    UNIQUE KEY `UX_CourseInstructors_BatchId_InstructorId` (`BatchId`, `InstructorId`),
    KEY `IX_CourseInstructors_BatchId_SortOrder` (`BatchId`, `SortOrder`),
    KEY `IX_CourseInstructors_InstructorId` (`InstructorId`),
    CONSTRAINT `FK_CourseInstructors_Instructors_InstructorId`
        FOREIGN KEY (`InstructorId`) REFERENCES `Instructors` (`InstructorId`) ON DELETE RESTRICT
) ENGINE=InnoDB CHARACTER SET utf8mb4;");

        await SeedPrimaryInstructorsAsync();
    }

    private async Task SeedPrimaryInstructorsAsync()
    {
        if (!await TableExistsAsync("Courses") ||
            !await TableExistsAsync("Instructors") ||
            !await TableExistsAsync("CourseBatches") ||
            !await ColumnExistsAsync("CourseInstructors", "BatchId"))
            return;

        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `CourseInstructors` (`BatchId`, `InstructorId`, `SortOrder`)
SELECT b.`BatchId`, c.`InstructorId`, 0
FROM `Courses` c
INNER JOIN `CourseBatches` b ON b.`CourseId` = c.`CourseId`
INNER JOIN `Instructors` i ON i.`InstructorId` = c.`InstructorId`
LEFT JOIN `CourseInstructors` ci
    ON ci.`BatchId` = b.`BatchId`
   AND ci.`InstructorId` = c.`InstructorId`
WHERE c.`InstructorId` IS NOT NULL
  AND c.`InstructorId` <> 0
  AND ci.`CourseInstructorId` IS NULL;");
    }

    private async Task<bool> ColumnExistsAsync(string tableName, string columnName)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldCloseConnection = connection.State != ConnectionState.Open;
        try
        {
            if (shouldCloseConnection)
                await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*)
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME = @tableName
  AND COLUMN_NAME = @columnName;";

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
            if (shouldCloseConnection && connection.State == ConnectionState.Open)
                await connection.CloseAsync();
        }
    }

    private async Task<bool> TableExistsAsync(string tableName)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldCloseConnection = connection.State != ConnectionState.Open;
        try
        {
            if (shouldCloseConnection)
                await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*)
FROM INFORMATION_SCHEMA.TABLES
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME = @tableName;";

            var parameter = command.CreateParameter();
            parameter.ParameterName = "@tableName";
            parameter.Value = tableName;
            command.Parameters.Add(parameter);

            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldCloseConnection && connection.State == ConnectionState.Open)
                await connection.CloseAsync();
        }
    }
}
