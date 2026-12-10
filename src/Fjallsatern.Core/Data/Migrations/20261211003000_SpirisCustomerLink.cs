using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <summary>The member's customer id and number in Spiris.</summary>
    public partial class SpirisCustomerLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SpirisCustomerId",
                table: "Members",
                type: "varchar(36)",
                maxLength: 36,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SpirisCustomerNumber",
                table: "Members",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Members_SpirisCustomerId",
                table: "Members",
                column: "SpirisCustomerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Members_SpirisCustomerId",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "SpirisCustomerId",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "SpirisCustomerNumber",
                table: "Members");
        }
    }
}
