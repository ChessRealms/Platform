using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

internal static class PostgresQuickPlayCooldown
{
    private const int Threshold = 3;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(60);

    internal static async Task RecordAsync(PlatformDbContext database, Guid playerId, Guid offerId,
        QuickPlayCooldownOutcomeKind kind, DateTimeOffset occurredAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        database.QuickPlayCooldownOutcomes.Add(new(playerId, offerId, kind, occurredAt));
        await EvaluateAsync(database, playerId, now, cancellationToken);
    }

    // The prior deadline is also the lower bound for the next count, so advancing it consumes the outcomes
    // while preserving their deduplication keys until they age out.
    internal static async Task<DateTimeOffset?> EvaluateAsync(PlatformDbContext database, Guid playerId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        QuickPlayCooldown? cooldown = await database.QuickPlayCooldowns.FindAsync([playerId], cancellationToken);
        if (cooldown?.Until > now)
        {
            return cooldown.Until;
        }

        DateTimeOffset cutoff = QuickPlayCooldownOutcome.Cutoff(now);
        DateTimeOffset? previousDeadline = cooldown?.Until;
        int pending = database.ChangeTracker.Entries<QuickPlayCooldownOutcome>()
            .Count(entry => entry.State == EntityState.Added && entry.Entity.PlayerId == playerId
                && entry.Entity.OccurredAt > cutoff && entry.Entity.OccurredAt <= now
                && (previousDeadline is null || entry.Entity.OccurredAt >= previousDeadline));
        int needed = Threshold - pending;
        if (needed > 0 && await database.QuickPlayCooldownOutcomes
            .Where(outcome => outcome.PlayerId == playerId && outcome.OccurredAt > cutoff && outcome.OccurredAt <= now
                && (previousDeadline == null || outcome.OccurredAt >= previousDeadline))
            .Take(needed).CountAsync(cancellationToken) < needed)
        {
            return null;
        }

        DateTimeOffset until = now + Duration;
        if (cooldown is null)
        {
            database.QuickPlayCooldowns.Add(new(playerId, until));
        }
        else
        {
            cooldown.Renew(until);
        }
        return until;
    }
}
