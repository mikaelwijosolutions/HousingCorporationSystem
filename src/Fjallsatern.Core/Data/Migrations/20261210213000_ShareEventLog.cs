using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShareEventLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShareEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ShareId = table.Column<int>(type: "int", nullable: true),
                    SearchCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true),
                    ListingId = table.Column<int>(type: "int", nullable: true),
                    InterestId = table.Column<int>(type: "int", nullable: true),
                    Action = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    MemberId = table.Column<int>(type: "int", nullable: true),
                    MemberName = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: true),
                    Actor = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    ByAdministrator = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShareEvents", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ShareEvents_MemberId",
                table: "ShareEvents",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareEvents_ShareId_AtUtc",
                table: "ShareEvents",
                columns: new[] { "ShareId", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShareEvents");
        }
    }
}
