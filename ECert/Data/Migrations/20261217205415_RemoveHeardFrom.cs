using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveHeardFrom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Guarded drops: a legacy database may already lack the column and MySQL has no
            // DROP COLUMN IF EXISTS.
            migrationBuilder.Sql(DropColumnIfExists("Students", "HeardFrom"));
            migrationBuilder.Sql(DropColumnIfExists("Registrations", "HeardFrom"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HeardFrom",
                table: "Students",
                type: "varchar(80)",
                maxLength: 80,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "HeardFrom",
                table: "Registrations",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        private static string DropColumnIfExists(string table, string column) => $"""
            SET @dropSql := (SELECT IF(COUNT(*) = 0, 'DO 0',
                'ALTER TABLE `{table}` DROP COLUMN `{column}`')
              FROM INFORMATION_SCHEMA.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}');
            PREPARE dropStmt FROM @dropSql;
            EXECUTE dropStmt;
            DEALLOCATE PREPARE dropStmt;
            """;
    }
}
