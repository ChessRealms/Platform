using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UnusedInvitationRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClosedAt",
                table: "PrivateLobbies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InvitationClosedAt",
                table: "Games",
                type: "timestamp with time zone",
                nullable: true);

            // The first invitation records could close before the schema tracked expiry.
            migrationBuilder.Sql("""
                UPDATE "Games"
                SET "InvitationClosedAt" = COALESCE("CreatedAt" + interval '5 minutes', statement_timestamp())
                WHERE "CreationOrigin" = 'DirectInvitation' AND "StartedAt" IS NULL AND "InvitationExpiresAt" IS NULL
                    AND "Status" IN ('Declined', 'Cancelled', 'Expired')
                """);

            // Keep the cleanup scan ordered by the effective close time across both ways of closing.
            migrationBuilder.Sql("""
                CREATE INDEX "IX_Games_UnusedInvitationRetention"
                ON "Games" ((COALESCE("InvitationClosedAt", "InvitationExpiresAt")), "Id")
                WHERE "CreationOrigin" = 'DirectInvitation' AND "StartedAt" IS NULL
                    AND "Status" IN ('Pending', 'Declined', 'Cancelled', 'Expired')
                """);
            migrationBuilder.Sql("""
                CREATE INDEX "IX_PrivateLobbies_UnusedInvitationRetention"
                ON "PrivateLobbies" ((COALESCE("ClosedAt", "ExpiresAt")), "Id")
                WHERE "GameId" IS NULL AND "Status" IN ('Open', 'Cancelled', 'Expired')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Games_UnusedInvitationRetention", table: "Games");
            migrationBuilder.DropIndex(name: "IX_PrivateLobbies_UnusedInvitationRetention", table: "PrivateLobbies");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "PrivateLobbies");

            migrationBuilder.DropColumn(
                name: "InvitationClosedAt",
                table: "Games");
        }
    }
}
