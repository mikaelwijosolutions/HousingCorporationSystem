using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CoOwnerChangeRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CoOwnerChangeRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    RequestedByMemberId = table.Column<int>(type: "int", nullable: false),
                    CoOwnerMemberId = table.Column<int>(type: "int", nullable: true),
                    FirstName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    LastName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    PersonalNumberEncrypted = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    PersonalNumberLookup = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    StreetAddress = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    PostalAddress = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Email = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    MobilePhone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RequestedBy = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DecidedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    DecisionNote = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CoOwnerChangeRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CoOwnerChangeRequests_Members_RequestedByMemberId",
                        column: x => x.RequestedByMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CoOwnerChangeRequests_Shares_ShareId",
                        column: x => x.ShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CoOwnerChangeRequests_RequestedByMemberId",
                table: "CoOwnerChangeRequests",
                column: "RequestedByMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CoOwnerChangeRequests_ShareId_Status",
                table: "CoOwnerChangeRequests",
                columns: new[] { "ShareId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CoOwnerChangeRequests_Status_RequestedAtUtc",
                table: "CoOwnerChangeRequests",
                columns: new[] { "Status", "RequestedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CoOwnerChangeRequests");
        }
    }
}
