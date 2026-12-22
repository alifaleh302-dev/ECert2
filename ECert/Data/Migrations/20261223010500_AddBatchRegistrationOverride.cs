using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ECert.Data.Migrations;

[DbContext(typeof(ECertDbContext))]
[Migration("20261223010500_AddBatchRegistrationOverride")]
public sealed class AddBatchRegistrationOverride : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "RegistrationOpenDuringStudy",
            table: "CourseBatches",
            type: "tinyint(1)",
            nullable: false,
            defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "RegistrationOpenDuringStudy", table: "CourseBatches");
}
