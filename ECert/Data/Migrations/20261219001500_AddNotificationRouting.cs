using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(NotificationRoutingSchema.CreateRules);
            migrationBuilder.Sql(NotificationRoutingSchema.AddVisibility("InAppNotifications"));
            migrationBuilder.Sql(NotificationRoutingSchema.AddVisibility("Notifications"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable("NotificationRoutingRules");
            migrationBuilder.DropColumn("ShowInPortal", "InAppNotifications");
            migrationBuilder.DropColumn("ShowInPortal", "Notifications");
        }
    }
}
