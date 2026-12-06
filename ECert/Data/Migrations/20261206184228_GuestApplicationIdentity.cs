using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <summary>
    /// Adds the guest-application identity model without touching legacy columns owned by the
    /// idempotent schema services. Existing applications stay linked: the backfill marks every row
    /// that already has a StudentId as <c>Linked</c> before any guest application can exist.
    /// </summary>
    public partial class GuestApplicationIdentity : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "StudentId",
                table: "Applications",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<string>(
                name: "IdentityStatus",
                table: "Applications",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unresolved")
                .Annotation("MySql:CharSet", "utf8mb4");

            // Existing applications already had a student link; only guest rows are unresolved.
            migrationBuilder.Sql(
                "UPDATE `Applications` SET `IdentityStatus` = 'Linked' WHERE `StudentId` IS NOT NULL;");

            migrationBuilder.AddColumn<DateTime>(
                name: "IdentityResolvedAt",
                table: "Applications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdentityResolvedBy",
                table: "Applications",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "IdentityResolutionNote",
                table: "Applications",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedDataUpdatedAt",
                table: "Applications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ApplicationPhoneVerifications",
                columns: table => new
                {
                    ApplicationPhoneVerificationId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ApplicationId = table.Column<int>(type: "int", nullable: true),
                    Purpose = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Channel = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Destination = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CodeHash = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    ConsumedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    VerifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ClientAddress = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationPhoneVerifications", x => x.ApplicationPhoneVerificationId);
                    table.ForeignKey(
                        name: "FK_ApplicationPhoneVerifications_Applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "Applications",
                        principalColumn: "ApplicationId",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "GuestApplicationAccessTokens",
                columns: table => new
                {
                    GuestApplicationAccessTokenId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ApplicationId = table.Column<int>(type: "int", nullable: false),
                    TokenHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RevokedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RevokedReason = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LastUsedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UseCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GuestApplicationAccessTokens", x => x.GuestApplicationAccessTokenId);
                    table.ForeignKey(
                        name: "FK_GuestApplicationAccessTokens_Applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "Applications",
                        principalColumn: "ApplicationId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.Sql(
                "UPDATE `Applications` SET `IdentityStatus` = 'Linked' " +
                "WHERE `StudentId` IS NOT NULL AND (`IdentityStatus` IS NULL OR `IdentityStatus` = '');");
            migrationBuilder.Sql(
                "UPDATE `Applications` SET `IdentityStatus` = 'Unresolved' " +
                "WHERE `StudentId` IS NULL AND (`IdentityStatus` IS NULL OR `IdentityStatus` = '');");

            migrationBuilder.CreateIndex(
                name: "IX_Applications_IdentityStatus_SubmittedAt",
                table: "Applications",
                columns: new[] { "IdentityStatus", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Applications_SubmittedEmail",
                table: "Applications",
                column: "SubmittedEmail");

            migrationBuilder.CreateIndex(
                name: "IX_Applications_SubmittedPhone",
                table: "Applications",
                column: "SubmittedPhone");

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationPhoneVerifications_ApplicationId_Purpose",
                table: "ApplicationPhoneVerifications",
                columns: new[] { "ApplicationId", "Purpose" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationPhoneVerifications_Destination_Purpose_CreatedAt",
                table: "ApplicationPhoneVerifications",
                columns: new[] { "Destination", "Purpose", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationPhoneVerifications_ExpiresAt",
                table: "ApplicationPhoneVerifications",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_GuestApplicationAccessTokens_ApplicationId_RevokedAt",
                table: "GuestApplicationAccessTokens",
                columns: new[] { "ApplicationId", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GuestApplicationAccessTokens_TokenHash",
                table: "GuestApplicationAccessTokens",
                column: "TokenHash",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ApplicationPhoneVerifications");
            migrationBuilder.DropTable(name: "GuestApplicationAccessTokens");

            migrationBuilder.DropIndex(
                name: "IX_Applications_IdentityStatus_SubmittedAt",
                table: "Applications");

            migrationBuilder.DropIndex(
                name: "IX_Applications_SubmittedEmail",
                table: "Applications");

            migrationBuilder.DropIndex(
                name: "IX_Applications_SubmittedPhone",
                table: "Applications");

            migrationBuilder.DropColumn(name: "IdentityResolutionNote", table: "Applications");
            migrationBuilder.DropColumn(name: "IdentityResolvedAt", table: "Applications");
            migrationBuilder.DropColumn(name: "IdentityResolvedBy", table: "Applications");
            migrationBuilder.DropColumn(name: "IdentityStatus", table: "Applications");
            migrationBuilder.DropColumn(name: "SubmittedDataUpdatedAt", table: "Applications");

            migrationBuilder.AlterColumn<int>(
                name: "StudentId",
                table: "Applications",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }
    }
}
