using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwnershipTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OwnershipTransfers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ShareId = table.Column<int>(type: "int", nullable: true),
                    SearchCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    FromMemberId = table.Column<int>(type: "int", nullable: false),
                    FromName = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: false),
                    FromCategory = table.Column<int>(type: "int", nullable: false),
                    ToMemberId = table.Column<int>(type: "int", nullable: false),
                    ToName = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: false),
                    ToCategory = table.Column<int>(type: "int", nullable: false),
                    TransferredOn = table.Column<DateTime>(type: "date", nullable: false),
                    PriceText = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Price = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                    Note = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RecordedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnershipTransfers", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_OwnershipTransfers_FromMemberId",
                table: "OwnershipTransfers",
                column: "FromMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_OwnershipTransfers_ShareId",
                table: "OwnershipTransfers",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_OwnershipTransfers_ToMemberId",
                table: "OwnershipTransfers",
                column: "ToMemberId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OwnershipTransfers");
        }
    }
}
