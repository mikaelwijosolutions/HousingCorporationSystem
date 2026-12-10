using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SettingsInboxMemberLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "SeenAtUtc",
                table: "ArrivalNotices",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeenBy",
                table: "ArrivalNotices",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true);

            // Answers staff registered themselves are already seen; members' answers start in the inbox.
            migrationBuilder.Sql("UPDATE `ArrivalNotices` SET `SeenAtUtc` = `UpdatedAtUtc`, `SeenBy` = `UpdatedBy` WHERE `UpdatedByMemberId` IS NULL;");

            migrationBuilder.CreateTable(
                name: "AppSettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSettings", x => x.Key);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "MemberChanges",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    MemberName = table.Column<string>(type: "varchar(130)", maxLength: 130, nullable: true),
                    Field = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    OldValue = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    NewValue = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    Actor = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberChanges", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_MemberChanges_MemberId_AtUtc",
                table: "MemberChanges",
                columns: new[] { "MemberId", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppSettings");

            migrationBuilder.DropTable(
                name: "MemberChanges");

            migrationBuilder.DropColumn(
                name: "SeenAtUtc",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "SeenBy",
                table: "ArrivalNotices");
        }
    }
}
