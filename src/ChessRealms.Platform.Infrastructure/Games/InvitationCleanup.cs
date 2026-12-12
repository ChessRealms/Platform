using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

public sealed class InvitationCleanup(PlatformDbContext database, TimeProvider clock)
{
    private const int BatchSize = 100;

    public async Task<bool> RunBatchAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset cutoff = ClosedInvitationRetention.Cutoff(clock.GetUtcNow());
        // Lock the eligible versions before deletion and leave in-flight actions to the next pass.
        int invitations = await database.Database.ExecuteSqlInterpolatedAsync($"""
            WITH batch AS (
                SELECT "Id" FROM "Games"
                WHERE "CreationOrigin" = 'DirectInvitation' AND "StartedAt" IS NULL
                    AND "Status" IN ('Pending', 'Declined', 'Cancelled', 'Expired')
                    AND COALESCE("InvitationClosedAt", "InvitationExpiresAt") <= {cutoff}
                ORDER BY COALESCE("InvitationClosedAt", "InvitationExpiresAt"), "Id"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM "Games" AS game USING batch WHERE game."Id" = batch."Id"
            """, cancellationToken);

        int lobbies = await database.Database.ExecuteSqlInterpolatedAsync($"""
            WITH batch AS (
                SELECT "Id" FROM "PrivateLobbies"
                WHERE "GameId" IS NULL AND "Status" IN ('Open', 'Cancelled', 'Expired')
                    AND COALESCE("ClosedAt", "ExpiresAt") <= {cutoff}
                ORDER BY COALESCE("ClosedAt", "ExpiresAt"), "Id"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM "PrivateLobbies" AS lobby USING batch WHERE lobby."Id" = batch."Id"
            """, cancellationToken);

        return invitations == BatchSize || lobbies == BatchSize;
    }
}
