using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity;

public sealed class IdentityEmailCleanup(IdentityDbContext database, TimeProvider clock,
    IOptions<IdentityEmailCleanupOptions> options)
{
    public async Task<bool> RunBatchAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = now - TimeSpan.FromDays(7);
        int batchSize = options.Value.BatchSize;

        // Each statement commits independently. Other replicas can skip these rows and keep working.
        int sessions = await database.Database.ExecuteSqlInterpolatedAsync($"""
            WITH batch AS (
                SELECT "TokenHash" FROM identity."EmailConfirmationSessions"
                WHERE "ExpiresAt" <= {now}
                ORDER BY "ExpiresAt", "TokenHash"
                LIMIT {batchSize} FOR UPDATE SKIP LOCKED
            )
            DELETE FROM identity."EmailConfirmationSessions" AS s USING batch
            WHERE s."TokenHash" = batch."TokenHash"
            """, cancellationToken);

        // Only explicitly completed deliveries qualify. Active and future statuses must survive cleanup.
        // Legacy writers leave ProcessedAt null, including when they finish work after the upgrade.
        int confirmations = await database.Database.ExecuteSqlInterpolatedAsync($"""
            WITH batch AS (
                SELECT "Id" FROM identity."EmailConfirmationDeliveries"
                WHERE "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')
                    AND COALESCE("ProcessedAt", "CreatedAt") < {cutoff}
                ORDER BY COALESCE("ProcessedAt", "CreatedAt"), "Id"
                LIMIT {batchSize} FOR UPDATE SKIP LOCKED
            )
            DELETE FROM identity."EmailConfirmationDeliveries" AS d USING batch WHERE d."Id" = batch."Id"
            """, cancellationToken);

        int resets = await database.Database.ExecuteSqlInterpolatedAsync($"""
            WITH batch AS (
                SELECT "Id" FROM identity."PasswordResetEmailDeliveries"
                WHERE "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')
                    AND COALESCE("ProcessedAt", "CreatedAt") < {cutoff}
                ORDER BY COALESCE("ProcessedAt", "CreatedAt"), "Id"
                LIMIT {batchSize} FOR UPDATE SKIP LOCKED
            )
            DELETE FROM identity."PasswordResetEmailDeliveries" AS d USING batch WHERE d."Id" = batch."Id"
            """, cancellationToken);

        return sessions == batchSize || confirmations == batchSize || resets == batchSize;
    }
}
