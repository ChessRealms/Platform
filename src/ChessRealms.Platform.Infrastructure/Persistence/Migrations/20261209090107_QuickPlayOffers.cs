using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuickPlayOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuickPlayTickets_PlayerId",
                table: "QuickPlayTickets");

            migrationBuilder.AddColumn<Guid>(
                name: "OfferId",
                table: "QuickPlayTickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuickPlayOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WhitePlayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlackPlayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    WhiteResponse = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    BlackResponse = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickPlayOffers", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayTickets_OfferId",
                table: "QuickPlayTickets",
                column: "OfferId");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayTickets_PlayerId",
                table: "QuickPlayTickets",
                column: "PlayerId",
                unique: true,
                filter: "\"Status\" IN ('Waiting', 'Offered')");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayOffers_Deadline",
                table: "QuickPlayOffers",
                column: "Deadline",
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.AddForeignKey(
                name: "FK_QuickPlayTickets_QuickPlayOffers_OfferId",
                table: "QuickPlayTickets",
                column: "OfferId",
                principalTable: "QuickPlayOffers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous server cannot recover an offer. Players can search again after rollback.
            migrationBuilder.Sql("""UPDATE "QuickPlayTickets" SET "Status" = 'Cancelled' WHERE "Status" = 'Offered'""");

            migrationBuilder.DropForeignKey(
                name: "FK_QuickPlayTickets_QuickPlayOffers_OfferId",
                table: "QuickPlayTickets");

            migrationBuilder.DropTable(
                name: "QuickPlayOffers");

            migrationBuilder.DropIndex(
                name: "IX_QuickPlayTickets_OfferId",
                table: "QuickPlayTickets");

            migrationBuilder.DropIndex(
                name: "IX_QuickPlayTickets_PlayerId",
                table: "QuickPlayTickets");

            migrationBuilder.DropColumn(
                name: "OfferId",
                table: "QuickPlayTickets");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayTickets_PlayerId",
                table: "QuickPlayTickets",
                column: "PlayerId",
                unique: true,
                filter: "\"Status\" = 'Waiting'");
        }
    }
}
