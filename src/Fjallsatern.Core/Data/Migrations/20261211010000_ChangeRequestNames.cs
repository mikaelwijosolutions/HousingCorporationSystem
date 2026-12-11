using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChangeRequestNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Members no longer change c/o themselves, but may ask to change their name (Mikael, 2026-12-11).
            migrationBuilder.DropColumn(
                name: "CareOf",
                table: "MemberChangeRequests");

            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "MemberChangeRequests",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastName",
                table: "MemberChangeRequests",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);

            // Requests already waiting keep the member's current name, so applying them doesn't blank it.
            migrationBuilder.Sql("UPDATE `MemberChangeRequests` r JOIN `Members` m ON m.`Id` = r.`MemberId` SET r.`FirstName` = NULLIF(m.`FirstName`, ''), r.`LastName` = NULLIF(m.`LastName`, '');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "MemberChangeRequests");

            migrationBuilder.DropColumn(
                name: "LastName",
                table: "MemberChangeRequests");

            migrationBuilder.AddColumn<string>(
                name: "CareOf",
                table: "MemberChangeRequests",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);
        }
    }
}
