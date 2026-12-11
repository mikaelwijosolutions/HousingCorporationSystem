using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class RentalRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsTemporary",
                table: "Members",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "RentalOffers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ShareWeekId = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    OfferedByMemberId = table.Column<int>(type: "int", nullable: true),
                    OfferedBy = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: true),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RentalOffers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RentalOffers_Members_OfferedByMemberId",
                        column: x => x.OfferedByMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RentalOffers_ShareWeeks_ShareWeekId",
                        column: x => x.ShareWeekId,
                        principalTable: "ShareWeeks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RentalOffers_Shares_ShareId",
                        column: x => x.ShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "RentalRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    CreatedMember = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    LoginReady = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Remark = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    FirstName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    LastName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    StreetAddress = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    PostalAddress = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Email = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    MobilePhone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Phone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    Guests = table.Column<int>(type: "int", nullable: true),
                    Message = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    GdprAcceptedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    GdprVersion = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DecidedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    DecisionNote = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    Fee = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                    PaidOn = table.Column<DateTime>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RentalRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RentalRequests_Members_MemberId",
                        column: x => x.MemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "RentalRequestWeeks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    RequestId = table.Column<int>(type: "int", nullable: false),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    ShareWeekId = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    OfferId = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RentalRequestWeeks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RentalRequestWeeks_RentalRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "RentalRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RentalRequestWeeks_ShareWeeks_ShareWeekId",
                        column: x => x.ShareWeekId,
                        principalTable: "ShareWeeks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_RentalOffers_OfferedByMemberId",
                table: "RentalOffers",
                column: "OfferedByMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalOffers_ShareId",
                table: "RentalOffers",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalOffers_ShareWeekId_Year_Status",
                table: "RentalOffers",
                columns: new[] { "ShareWeekId", "Year", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_RentalOffers_Status_Year",
                table: "RentalOffers",
                columns: new[] { "Status", "Year" });

            migrationBuilder.CreateIndex(
                name: "IX_RentalRequests_MemberId",
                table: "RentalRequests",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalRequests_Status_CreatedAtUtc",
                table: "RentalRequests",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RentalRequestWeeks_MemberId_Status",
                table: "RentalRequestWeeks",
                columns: new[] { "MemberId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_RentalRequestWeeks_RequestId",
                table: "RentalRequestWeeks",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalRequestWeeks_ShareWeekId_Year_Status",
                table: "RentalRequestWeeks",
                columns: new[] { "ShareWeekId", "Year", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RentalOffers");

            migrationBuilder.DropTable(
                name: "RentalRequestWeeks");

            migrationBuilder.DropTable(
                name: "RentalRequests");

            migrationBuilder.DropColumn(
                name: "IsTemporary",
                table: "Members");
        }
    }
}
