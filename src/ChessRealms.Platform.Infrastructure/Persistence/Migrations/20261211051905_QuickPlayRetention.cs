using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuickPlayRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClosedAt",
                table: "QuickPlayTickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousOfferId",
                table: "QuickPlayTickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClosedAt",
                table: "QuickPlayOffers",
                type: "timestamp with time zone",
                nullable: true);

            // Legacy terminal rows lack a reliable close time. Give them one recovery window after migration.
            migrationBuilder.Sql("""
                UPDATE "QuickPlayTickets" SET "ClosedAt" = CURRENT_TIMESTAMP
                WHERE "Status" NOT IN ('Waiting', 'Offered');

                UPDATE "QuickPlayOffers" SET "ClosedAt" = CURRENT_TIMESTAMP
                WHERE "Status" <> 'Pending';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayTickets_ClosedAt",
                table: "QuickPlayTickets",
                column: "ClosedAt",
                filter: "\"ClosedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayOffers_ClosedAt",
                table: "QuickPlayOffers",
                column: "ClosedAt",
                filter: "\"ClosedAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuickPlayTickets_ClosedAt",
                table: "QuickPlayTickets");

            migrationBuilder.DropIndex(
                name: "IX_QuickPlayOffers_ClosedAt",
                table: "QuickPlayOffers");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "QuickPlayTickets");

            migrationBuilder.DropColumn(
                name: "PreviousOfferId",
                table: "QuickPlayTickets");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "QuickPlayOffers");
        }
    }
}
