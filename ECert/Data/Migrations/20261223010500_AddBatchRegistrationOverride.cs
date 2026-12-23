using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ECert.Data.Migrations;

[DbContext(typeof(ECertDbContext))]
[Migration("20261223010500_AddBatchRegistrationOverride")]
public sealed class AddBatchRegistrationOverride : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Legacy startup adds the column before it creates migration history. Keep any existing
        // registration override intact and create the column only when it is missing.
        migrationBuilder.Sql("""
            SET @addBatchRegistrationOverride := (SELECT IF(COUNT(*) = 0,
                'ALTER TABLE `CourseBatches` ADD COLUMN `RegistrationOpenDuringStudy` TINYINT(1) NOT NULL DEFAULT 0',
                'DO 0')
              FROM INFORMATION_SCHEMA.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches'
                AND COLUMN_NAME = 'RegistrationOpenDuringStudy');
            PREPARE addBatchRegistrationOverride FROM @addBatchRegistrationOverride;
            EXECUTE addBatchRegistrationOverride;
            DEALLOCATE PREPARE addBatchRegistrationOverride;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "RegistrationOpenDuringStudy", table: "CourseBatches");
}
