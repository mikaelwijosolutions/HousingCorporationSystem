using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SpirisPushSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PushApprovedChangeRequests",
                table: "IntegrationConnections",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "PushMemberEdits",
                table: "IntegrationConnections",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PushApprovedChangeRequests",
                table: "IntegrationConnections");

            migrationBuilder.DropColumn(
                name: "PushMemberEdits",
                table: "IntegrationConnections");
        }
    }
}
