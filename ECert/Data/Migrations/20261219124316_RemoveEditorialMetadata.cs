using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    public partial class RemoveEditorialMetadata : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EditorialMetadataRemovalSchema.RetireRestrictedPosts, suppressTransaction: true);
            migrationBuilder.Sql(EditorialMetadataRemovalSchema.DropMetadata, suppressTransaction: true);
            // The current model also includes Refunds.ClosedAt/ClosedBy and Certificates.TraineeGender.
            // Those pre-existing columns are still owned by the financial and certificate schema services.
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Editorial metadata cannot be reconstructed. Restore the pre-upgrade database backup to roll back.");
    }
}
