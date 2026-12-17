using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CleaningOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CleaningChangedAtUtc",
                table: "ArrivalNotices",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CleaningOrdered",
                table: "ArrivalNotices",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "CleaningReminderSentAtUtc",
                table: "ArrivalNotices",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CleaningChangedAtUtc",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "CleaningOrdered",
                table: "ArrivalNotices");

            migrationBuilder.DropColumn(
                name: "CleaningReminderSentAtUtc",
                table: "ArrivalNotices");
        }
    }
}
