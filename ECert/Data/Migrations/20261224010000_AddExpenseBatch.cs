using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ECert.Data.Migrations;

/// <summary>Links an expense to a course batch. Existing rows stay general (NULL).</summary>
[DbContext(typeof(ECertDbContext))]
[Migration("20261224010000_AddExpenseBatch")]
public sealed class AddExpenseBatch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            SET @addExpenseBatch := (SELECT IF(COUNT(*) = 0,
                'ALTER TABLE `Expenses` ADD COLUMN `BatchId` INT NULL',
                'DO 0')
              FROM INFORMATION_SCHEMA.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Expenses'
                AND COLUMN_NAME = 'BatchId');
            PREPARE addExpenseBatch FROM @addExpenseBatch;
            EXECUTE addExpenseBatch;
            DEALLOCATE PREPARE addExpenseBatch;
            """);

        migrationBuilder.Sql("""
            SET @addExpenseBatchIndex := (SELECT IF(COUNT(*) = 0,
                'CREATE INDEX `IX_Expenses_BatchId` ON `Expenses` (`BatchId`)',
                'DO 0')
              FROM INFORMATION_SCHEMA.STATISTICS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Expenses'
                AND INDEX_NAME = 'IX_Expenses_BatchId');
            PREPARE addExpenseBatchIndex FROM @addExpenseBatchIndex;
            EXECUTE addExpenseBatchIndex;
            DEALLOCATE PREPARE addExpenseBatchIndex;
            """);

        migrationBuilder.Sql("""
            SET @addExpenseBatchFk := (SELECT IF(COUNT(*) = 0,
                'ALTER TABLE `Expenses` ADD CONSTRAINT `FK_Expenses_CourseBatches_BatchId` FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE RESTRICT',
                'DO 0')
              FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Expenses'
                AND CONSTRAINT_NAME = 'FK_Expenses_CourseBatches_BatchId');
            PREPARE addExpenseBatchFk FROM @addExpenseBatchFk;
            EXECUTE addExpenseBatchFk;
            DEALLOCATE PREPARE addExpenseBatchFk;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Expenses_CourseBatches_BatchId", table: "Expenses");
        migrationBuilder.DropIndex(name: "IX_Expenses_BatchId", table: "Expenses");
        migrationBuilder.DropColumn(name: "BatchId", table: "Expenses");
    }
}
