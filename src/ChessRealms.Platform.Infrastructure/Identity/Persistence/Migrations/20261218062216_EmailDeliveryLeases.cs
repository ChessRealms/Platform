using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessRealms.Platform.Infrastructure.Identity.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailDeliveryLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AvailableAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LeaseUntil",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutcomeReason",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessedAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SupersededByDeliveryId",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AvailableAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LeaseUntil",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutcomeReason",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessedAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SupersededByDeliveryId",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmailConfirmationDeliveryAttempts",
                schema: "identity",
                columns: table => new
                {
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailConfirmationDeliveryAttempts", x => new { x.DeliveryId, x.AttemptNumber });
                    table.CheckConstraint("CK_EmailConfirmationDeliveryAttempts_AttemptNumber", "\"AttemptNumber\" > 0");
                    table.CheckConstraint("CK_EmailConfirmationDeliveryAttempts_Completion", "(\"FinishedAt\" IS NULL AND \"Outcome\" IS NULL AND \"Reason\" IS NULL)\nOR (\"FinishedAt\" IS NOT NULL AND \"Outcome\" IS NOT NULL)");
                    table.CheckConstraint("CK_EmailConfirmationDeliveryAttempts_Outcome", "\"Outcome\" IN ('Accepted', 'NotAccepted', 'Unknown')");
                    table.CheckConstraint("CK_EmailConfirmationDeliveryAttempts_Reason", "\"Reason\" IN ('ProviderNotConfigured', 'ProviderFailure', 'InvalidAddress', 'AuthenticationFailed', 'TemporaryRejection', 'PermanentRejection', 'TransportInterrupted', 'LeaseExpired', 'Superseded', 'AlreadyConfirmed', 'Ineligible', 'RequestExpired')");
                    table.ForeignKey(
                        name: "FK_EmailConfirmationDeliveryAttempts_EmailConfirmationDeliveri~",
                        column: x => x.DeliveryId,
                        principalSchema: "identity",
                        principalTable: "EmailConfirmationDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PasswordResetEmailDeliveryAttempts",
                schema: "identity",
                columns: table => new
                {
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetEmailDeliveryAttempts", x => new { x.DeliveryId, x.AttemptNumber });
                    table.CheckConstraint("CK_PasswordResetEmailDeliveryAttempts_AttemptNumber", "\"AttemptNumber\" > 0");
                    table.CheckConstraint("CK_PasswordResetEmailDeliveryAttempts_Completion", "(\"FinishedAt\" IS NULL AND \"Outcome\" IS NULL AND \"Reason\" IS NULL)\nOR (\"FinishedAt\" IS NOT NULL AND \"Outcome\" IS NOT NULL)");
                    table.CheckConstraint("CK_PasswordResetEmailDeliveryAttempts_Outcome", "\"Outcome\" IN ('Accepted', 'NotAccepted', 'Unknown')");
                    table.CheckConstraint("CK_PasswordResetEmailDeliveryAttempts_Reason", "\"Reason\" IN ('ProviderNotConfigured', 'ProviderFailure', 'InvalidAddress', 'AuthenticationFailed', 'TemporaryRejection', 'PermanentRejection', 'TransportInterrupted', 'LeaseExpired', 'Superseded', 'AlreadyConfirmed', 'Ineligible', 'RequestExpired')");
                    table.ForeignKey(
                        name: "FK_PasswordResetEmailDeliveryAttempts_PasswordResetEmailDelive~",
                        column: x => x.DeliveryId,
                        principalSchema: "identity",
                        principalTable: "PasswordResetEmailDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailDeliveries_LeaseUntil_Id",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                columns: new[] { "LeaseUntil", "Id" },
                filter: "\"Status\" = 'Processing'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PasswordResetEmailDeliveries_AttemptCount",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                sql: "\"AttemptCount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PasswordResetEmailDeliveries_OutcomeReason",
                schema: "identity",
                table: "PasswordResetEmailDeliveries",
                sql: "\"OutcomeReason\" IN ('ProviderNotConfigured', 'ProviderFailure', 'InvalidAddress', 'AuthenticationFailed', 'TemporaryRejection', 'PermanentRejection', 'TransportInterrupted', 'LeaseExpired', 'Superseded', 'AlreadyConfirmed', 'Ineligible', 'RequestExpired')");

            migrationBuilder.CreateIndex(
                name: "IX_EmailConfirmationDeliveries_LeaseUntil_Id",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                columns: new[] { "LeaseUntil", "Id" },
                filter: "\"Status\" = 'Processing'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailConfirmationDeliveries_AttemptCount",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                sql: "\"AttemptCount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailConfirmationDeliveries_OutcomeReason",
                schema: "identity",
                table: "EmailConfirmationDeliveries",
                sql: "\"OutcomeReason\" IN ('ProviderNotConfigured', 'ProviderFailure', 'InvalidAddress', 'AuthenticationFailed', 'TemporaryRejection', 'PermanentRejection', 'TransportInterrupted', 'LeaseExpired', 'Superseded', 'AlreadyConfirmed', 'Ineligible', 'RequestExpired')");

            migrationBuilder.CreateIndex(
                name: "IX_EmailConfirmationDeliveryAttempts_DeliveryId",
                schema: "identity",
                table: "EmailConfirmationDeliveryAttempts",
                column: "DeliveryId",
                unique: true,
                filter: "\"FinishedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailDeliveryAttempts_DeliveryId",
                schema: "identity",
                table: "PasswordResetEmailDeliveryAttempts",
                column: "DeliveryId",
                unique: true,
                filter: "\"FinishedAt\" IS NULL");

            // A CHECK cannot compare the old and new counter. Legacy status updates do not touch it.
            migrationBuilder.Sql("""
                CREATE FUNCTION identity.reject_attempt_count_decrease() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'AttemptCount cannot decrease' USING ERRCODE = '23514';
                END;
                $$;
                """);

            // Keep the old (Status, CreatedAt) indexes for legacy dispatchers. The expression
            // indexes match the due-time and retention predicates, with Id breaking timestamp ties.
            foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
            {
                migrationBuilder.Sql($"""
                    CREATE TRIGGER prevent_attempt_count_decrease
                    BEFORE UPDATE OF "AttemptCount" ON identity."{table}"
                    FOR EACH ROW WHEN (NEW."AttemptCount" < OLD."AttemptCount")
                    EXECUTE FUNCTION identity.reject_attempt_count_decrease();

                    CREATE INDEX "IX_{table}_QueuedAt_Id" ON identity."{table}"
                        (COALESCE("AvailableAt", "CreatedAt"), "Id")
                        WHERE "Status" = 'Queued';
                    CREATE INDEX "IX_{table}_RetentionAt_Id" ON identity."{table}"
                        (COALESCE("ProcessedAt", "CreatedAt"), "Id")
                        WHERE "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain');
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
            {
                migrationBuilder.Sql($"""
                    DROP TRIGGER prevent_attempt_count_decrease ON identity."{table}";
                    DROP INDEX identity."IX_{table}_QueuedAt_Id";
                    DROP INDEX identity."IX_{table}_RetentionAt_Id";
                    """);
            }
            migrationBuilder.Sql("DROP FUNCTION identity.reject_attempt_count_decrease();");

            migrationBuilder.DropTable(
                name: "EmailConfirmationDeliveryAttempts",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "PasswordResetEmailDeliveryAttempts",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "IX_PasswordResetEmailDeliveries_LeaseUntil_Id",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PasswordResetEmailDeliveries_AttemptCount",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PasswordResetEmailDeliveries_OutcomeReason",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_EmailConfirmationDeliveries_LeaseUntil_Id",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailConfirmationDeliveries_AttemptCount",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailConfirmationDeliveries_OutcomeReason",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "AvailableAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "LeaseUntil",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "OutcomeReason",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "SupersededByDeliveryId",
                schema: "identity",
                table: "PasswordResetEmailDeliveries");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "AvailableAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "LeaseUntil",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "OutcomeReason",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                schema: "identity",
                table: "EmailConfirmationDeliveries");

            migrationBuilder.DropColumn(
                name: "SupersededByDeliveryId",
                schema: "identity",
                table: "EmailConfirmationDeliveries");
        }
    }
}
