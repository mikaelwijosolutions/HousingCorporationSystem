using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ArrivalNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArrivalNotices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ShareWeekId = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Note = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedBy = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    UpdatedByMemberId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrivalNotices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrivalNotices_Members_UpdatedByMemberId",
                        column: x => x.UpdatedByMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ArrivalNotices_ShareWeeks_ShareWeekId",
                        column: x => x.ShareWeekId,
                        principalTable: "ShareWeeks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ArrivalNotices_Shares_ShareId",
                        column: x => x.ShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ArrivalNotices_ShareId",
                table: "ArrivalNotices",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrivalNotices_ShareWeekId_Year",
                table: "ArrivalNotices",
                columns: new[] { "ShareWeekId", "Year" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrivalNotices_UpdatedByMemberId",
                table: "ArrivalNotices",
                column: "UpdatedByMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrivalNotices_Year_ShareId",
                table: "ArrivalNotices",
                columns: new[] { "Year", "ShareId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrivalNotices");
        }
    }
}
