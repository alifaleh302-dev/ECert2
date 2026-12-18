using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOtpPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OtpPolicy",
                columns: table => new
                {
                    OtpPolicyId = table.Column<int>(type: "int", nullable: false),
                    CodeLength = table.Column<int>(type: "int", nullable: false, defaultValue: 6),
                    TtlMinutes = table.Column<int>(type: "int", nullable: false, defaultValue: 5),
                    MaxAttempts = table.Column<int>(type: "int", nullable: false, defaultValue: 5),
                    MaxSendsPerWindow = table.Column<int>(type: "int", nullable: false, defaultValue: 5),
                    WindowMinutes = table.Column<int>(type: "int", nullable: false, defaultValue: 15),
                    ResendCooldownSeconds = table.Column<int>(type: "int", nullable: false, defaultValue: 60),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedBy = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OtpPolicy", x => x.OtpPolicyId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OtpPolicy");
        }
    }
}
