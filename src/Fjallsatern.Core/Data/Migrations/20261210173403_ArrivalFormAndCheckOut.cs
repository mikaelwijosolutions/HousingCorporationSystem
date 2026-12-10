using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ArrivalFormAndCheckOut : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Note",
                table: "ArrivalNotices",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CarRegistration",
                table: "ArrivalNotices",
                type: "varchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                table: "ArrivalNotices",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactPhone",
                table: "ArrivalNotices",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FirewoodCartons",
                table: "ArrivalNotices",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "GuestName",
                table: "ArrivalNotices",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Guests",
                table: "ArrivalNotices",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LinenSets",
                table: "ArrivalNotices",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Pets",
                table: "ArrivalNotices",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CheckOutReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ShareWeekId = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    KeyReturned = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    FireplaceCleaned = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    EverythingPaid = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    FinalCleaningDone = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Message = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    GuestName = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    ContactEmail = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    ContactPhone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SubmittedBy = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    SubmittedByMemberId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckOutReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckOutReports_Members_SubmittedByMemberId",
                        column: x => x.SubmittedByMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CheckOutReports_ShareWeeks_ShareWeekId",
                        column: x => x.ShareWeekId,
                        principalTable: "ShareWeeks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CheckOutReports_Shares_ShareId",
                        column: x => x.ShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CheckOutReports_ShareId",
                table: "CheckOutReports",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckOutReports_ShareWeekId_Year",
                table: "CheckOutReports",
                columns: new[] { "ShareWeekId", "Year" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckOutReports_SubmittedByMemberId",
                table: "CheckOutReports",
                column: "SubmittedByMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckOutReports_Year_ShareId",
                table: "CheckOutReports",
                columns: new[] { "Year", "ShareId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CheckOutReports");

            migrationBuilder.DropColumn(
                name: "CarRegistration",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "ContactEmail",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "ContactPhone",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "FirewoodCartons",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "GuestName",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "Guests",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "LinenSets",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "Pets",
                table: "ArrivalNotices");

            migrationBuilder.AlterColumn<string>(
                name: "Note",
                table: "ArrivalNotices",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(1000)",
                oldMaxLength: 1000,
                oldNullable: true);
        }
    }
}
