using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BoardDutiesBylaws : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BoardApprovedAtUtc",
                table: "ShareInterests",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BoardDecidedBy",
                table: "ShareInterests",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BoardDeclineReason",
                table: "ShareInterests",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BoardApprovedBy",
                table: "OwnershipTransfers",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BoardApprovedOn",
                table: "OwnershipTransfers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ConfirmationRequired",
                table: "OwnershipTransfers",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "FromConfirmedAtUtc",
                table: "OwnershipTransfers",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FromConfirmedVia",
                table: "OwnershipTransfers",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ToConfirmedAtUtc",
                table: "OwnershipTransfers",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToConfirmedVia",
                table: "OwnershipTransfers",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NoticeByEmailSince",
                table: "Members",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BoardApprovedAtUtc",
                table: "ShareInterests");

            migrationBuilder.DropColumn(
                name: "BoardDecidedBy",
                table: "ShareInterests");

            migrationBuilder.DropColumn(
                name: "BoardDeclineReason",
                table: "ShareInterests");

            migrationBuilder.DropColumn(
                name: "BoardApprovedBy",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "BoardApprovedOn",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "ConfirmationRequired",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "FromConfirmedAtUtc",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "FromConfirmedVia",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "ToConfirmedAtUtc",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "ToConfirmedVia",
                table: "OwnershipTransfers");

            migrationBuilder.DropColumn(
                name: "NoticeByEmailSince",
                table: "Members");
        }
    }
}
