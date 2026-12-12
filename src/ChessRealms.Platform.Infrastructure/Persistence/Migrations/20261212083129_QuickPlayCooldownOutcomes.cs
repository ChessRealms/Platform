using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuickPlayCooldownOutcomes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GameStartRequestedBy",
                table: "QuickPlayOffers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TracksCooldownMisses",
                table: "QuickPlayOffers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "QuickPlayCooldownOutcomes",
                columns: table => new
                {
                    PlayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OfferId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickPlayCooldownOutcomes", x => new { x.PlayerId, x.OfferId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayCooldownOutcomes_OccurredAt",
                table: "QuickPlayCooldownOutcomes",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPlayCooldownOutcomes_PlayerId_OccurredAt",
                table: "QuickPlayCooldownOutcomes",
                columns: new[] { "PlayerId", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuickPlayCooldownOutcomes");

            migrationBuilder.DropColumn(
                name: "GameStartRequestedBy",
                table: "QuickPlayOffers");

            migrationBuilder.DropColumn(
                name: "TracksCooldownMisses",
                table: "QuickPlayOffers");
        }
    }
}
