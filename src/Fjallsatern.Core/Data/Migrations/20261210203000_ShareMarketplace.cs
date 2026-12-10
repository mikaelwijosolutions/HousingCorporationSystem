using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Fjallsatern.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShareMarketplace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShareListings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    ShareId = table.Column<int>(type: "int", nullable: false),
                    SellerMemberId = table.Column<int>(type: "int", nullable: false),
                    PriceText = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Price = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShareListings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShareListings_Members_SellerMemberId",
                        column: x => x.SellerMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShareListings_Shares_ShareId",
                        column: x => x.ShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ShareInterests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    ListingId = table.Column<int>(type: "int", nullable: false),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    OfferedShareId = table.Column<int>(type: "int", nullable: true),
                    PriceText = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Message = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    AgreedPriceText = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    BuyerConfirmedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SellerConfirmedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShareInterests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShareInterests_Members_MemberId",
                        column: x => x.MemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShareInterests_ShareListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "ShareListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ShareInterests_Shares_OfferedShareId",
                        column: x => x.OfferedShareId,
                        principalTable: "Shares",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ShareInterests_ListingId",
                table: "ShareInterests",
                column: "ListingId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareInterests_MemberId",
                table: "ShareInterests",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareInterests_OfferedShareId",
                table: "ShareInterests",
                column: "OfferedShareId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareListings_SellerMemberId",
                table: "ShareListings",
                column: "SellerMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareListings_ShareId",
                table: "ShareListings",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareListings_Status_Kind",
                table: "ShareListings",
                columns: new[] { "Status", "Kind" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShareInterests");

            migrationBuilder.DropTable(
                name: "ShareListings");
        }
    }
}
