using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVerificationAndProfileApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PhoneVerifiedAt",
                table: "Students",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedAcademicLevel",
                table: "StudentProfileChangeRequests",
                type: "varchar(80)",
                maxLength: 80,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "RequestedAcademicSpecializationId",
                table: "StudentProfileChangeRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RequestedCollegeId",
                table: "StudentProfileChangeRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedCollegeName",
                table: "StudentProfileChangeRequests",
                type: "varchar(160)",
                maxLength: 160,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RequestedGender",
                table: "StudentProfileChangeRequests",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RequestedSpecializationName",
                table: "StudentProfileChangeRequests",
                type: "varchar(160)",
                maxLength: 160,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "RequestedUniversityId",
                table: "StudentProfileChangeRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedUniversityName",
                table: "StudentProfileChangeRequests",
                type: "varchar(160)",
                maxLength: 160,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "PushSentAt",
                table: "Notifications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StudentId",
                table: "Notifications",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_StudentId_Status",
                table: "Notifications",
                columns: new[] { "StudentId", "Status" });

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Students_StudentId",
                table: "Notifications",
                column: "StudentId",
                principalTable: "Students",
                principalColumn: "StudentId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Students_StudentId",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_StudentId_Status",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "PhoneVerifiedAt",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "RequestedAcademicLevel",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedAcademicSpecializationId",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedCollegeId",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedCollegeName",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedGender",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedSpecializationName",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedUniversityId",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "RequestedUniversityName",
                table: "StudentProfileChangeRequests");

            migrationBuilder.DropColumn(
                name: "PushSentAt",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "StudentId",
                table: "Notifications");
        }
    }
}
