using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Identity.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RequireEmailDeliveryLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
            {
                // Move the previous retention cutoff into the row once, before dropping the expression index.
                migrationBuilder.Sql($"""
                    UPDATE identity."{table}" SET "ProcessedAt" = "CreatedAt"
                    WHERE "ProcessedAt" IS NULL AND "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain');
                    DROP INDEX identity."IX_{table}_RetentionAt_Id";
                    """);
            }

            migrationBuilder.DropIndex(
                name: "IX_PasswordResetEmailDeliveries_Status_CreatedAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_EmailConfirmationDeliveries_Status_CreatedAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailDeliveries_ProcessedAt_Id",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                columns: new[] { "ProcessedAt", "Id" },
                filter: "\"Status\" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')");

            migrationBuilder.CreateIndex(
                name: "IX_EmailConfirmationDeliveries_ProcessedAt_Id",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                columns: new[] { "ProcessedAt", "Id" },
                filter: "\"Status\" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
            {
                migrationBuilder.Sql($"""
                    CREATE INDEX "IX_{table}_RetentionAt_Id" ON identity."{table}"
                        (COALESCE("ProcessedAt", "CreatedAt"), "Id")
                        WHERE "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain');
                    """);
            }

            migrationBuilder.DropIndex(
                name: "IX_PasswordResetEmailDeliveries_ProcessedAt_Id",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_EmailConfirmationDeliveries_ProcessedAt_Id",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailDeliveries_Status_CreatedAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailConfirmationDeliveries_Status_CreatedAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                columns: new[] { "Status", "CreatedAt" });
        }
    }
}
