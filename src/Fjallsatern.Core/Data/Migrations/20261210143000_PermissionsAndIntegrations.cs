using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PermissionsAndIntegrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The single Admin role becomes Systemadmin and Board becomes Läsa, so existing logins keep their access.
            // The other permission roles are created by "migrate" and at startup.
            migrationBuilder.Sql("UPDATE `AspNetRoles` SET `Name` = 'SystemAdmin', `NormalizedName` = 'SYSTEMADMIN' WHERE `NormalizedName` = 'ADMIN';");
            migrationBuilder.Sql("UPDATE `AspNetRoles` SET `Name` = 'Read', `NormalizedName` = 'READ' WHERE `NormalizedName` = 'BOARD';");

            migrationBuilder.CreateTable(
                name: "IntegrationConnections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Provider = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ClientId = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    ClientSecretEncrypted = table.Column<string>(type: "longtext", nullable: true),
                    AuthorizeUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    TokenUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    RevocationUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    Scopes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    AuthorizeExtraParameters = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    ApiBaseUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    AccessTokenEncrypted = table.Column<string>(type: "longtext", nullable: true),
                    RefreshTokenEncrypted = table.Column<string>(type: "longtext", nullable: true),
                    AccessTokenExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ConnectedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ConnectedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    AccountName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedBy = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true),
                    LastError = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegrationConnections", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationConnections_Provider",
                table: "IntegrationConnections",
                column: "Provider",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IntegrationConnections");

            migrationBuilder.Sql("UPDATE `AspNetRoles` SET `Name` = 'Admin', `NormalizedName` = 'ADMIN' WHERE `NormalizedName` = 'SYSTEMADMIN';");
            migrationBuilder.Sql("UPDATE `AspNetRoles` SET `Name` = 'Board', `NormalizedName` = 'BOARD' WHERE `NormalizedName` = 'READ';");
        }
    }
}
