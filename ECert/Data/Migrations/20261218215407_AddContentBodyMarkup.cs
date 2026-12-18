using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddContentBodyMarkup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Legacy database bootstrap may add the column before baselining migration history.
            migrationBuilder.Sql("""
                SET @addContentMarkup := (SELECT IF(COUNT(*) = 0,
                    'ALTER TABLE `ContentItems` ADD COLUMN `BodyMarkup` LONGTEXT NULL', 'DO 0')
                  FROM INFORMATION_SCHEMA.COLUMNS
                  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'ContentItems' AND COLUMN_NAME = 'BodyMarkup');
                PREPARE addContentMarkup FROM @addContentMarkup;
                EXECUTE addContentMarkup;
                DEALLOCATE PREPARE addContentMarkup;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "BodyMarkup", table: "ContentItems");
        }
    }
}
