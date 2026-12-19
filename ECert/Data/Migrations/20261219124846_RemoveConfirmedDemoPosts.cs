using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    public partial class RemoveConfirmedDemoPosts : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The user confirmed the only two editorial rows are demo data. The source identifier
            // and exact title must each match, and an unexpected third row blocks both deletions.
            // Delete the linked legacy sources too; otherwise the next startup will mirror them again.
            migrationBuilder.Sql("""
                DELETE item, legacy
                FROM `ContentItems` item
                LEFT JOIN `Posts` legacy ON legacy.`PostId` = item.`LegacyPostId`
                CROSS JOIN (
                    SELECT COUNT(*) AS row_count,
                           SUM(CASE WHEN BINARY `Slug` = BINARY 'news234' AND BINARY `Title` = BINARY 'عاااجل' THEN 1 ELSE 0 END) AS first_demo,
                           SUM(CASE WHEN `LegacyPostId` = 2 AND BINARY `Title` = BINARY 'خصم 20% على دورات الصيف' THEN 1 ELSE 0 END) AS second_demo
                    FROM `ContentItems`
                ) verified
                CROSS JOIN (
                    SELECT COUNT(*) AS unmirrored_count
                    FROM `Posts` source
                    LEFT JOIN `ContentItems` mirror ON mirror.`LegacyPostId` = source.`PostId`
                    WHERE mirror.`Id` IS NULL
                ) extra
                WHERE verified.row_count = 2 AND verified.first_demo = 1 AND verified.second_demo = 1
                  AND extra.unmirrored_count = 0
                  AND ((BINARY item.`Slug` = BINARY 'news234' AND BINARY item.`Title` = BINARY 'عاااجل') OR
                       (item.`LegacyPostId` = 2 AND BINARY item.`Title` = BINARY 'خصم 20% على دورات الصيف'));
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Deleted demo posts can only be recovered from a pre-upgrade database backup.");
    }
}
