using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

public sealed class QuickPlayCleanup(PlatformDbContext database, TimeProvider clock)
{
    private const int BatchSize = 100;

    public async Task<bool> RunBatchAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = QuickPlayRetention.Cutoff(now);

        QuickPlayOffer[] overdue = await database.QuickPlayOffers
            .Where(offer => offer.Status == QuickPlayOfferStatus.Pending && offer.Deadline <= now)
            .OrderBy(offer => offer.Deadline).ThenBy(offer => offer.Id).Take(BatchSize).ToArrayAsync(cancellationToken);
        foreach (QuickPlayOffer offer in overdue)
        {
            await PostgresGameParticipation.ResolveDueOfferAsync(database, offer, now, cancellationToken);
        }
        await database.SaveChangesAsync(cancellationToken);

        DateTimeOffset outcomeCutoff = QuickPlayCooldownOutcome.Cutoff(now);
        int deletedOutcomes = await database.QuickPlayCooldownOutcomes.Where(outcome => outcome.OccurredAt <= outcomeCutoff)
            .OrderBy(outcome => outcome.OccurredAt).ThenBy(outcome => outcome.PlayerId).ThenBy(outcome => outcome.OfferId)
            .Take(BatchSize).ExecuteDeleteAsync(cancellationToken);
        int deletedCooldowns = await database.QuickPlayCooldowns.Where(cooldown => cooldown.Until <= outcomeCutoff)
            .OrderBy(cooldown => cooldown.Until).ThenBy(cooldown => cooldown.PlayerId)
            .Take(BatchSize).ExecuteDeleteAsync(cancellationToken);
        int deletedTickets = await database.QuickPlayTickets
            .Where(ticket => ticket.ClosedAt <= cutoff || (ticket.Status == QuickPlayStatus.Waiting && ticket.ExpiresAt <= cutoff))
            .OrderBy(ticket => ticket.Sequence).Take(BatchSize).ExecuteDeleteAsync(cancellationToken);
        Guid[] expiredOffers = await database.QuickPlayOffers.Where(offer => offer.ClosedAt <= cutoff)
            .OrderBy(offer => offer.ClosedAt).ThenBy(offer => offer.Id).Take(BatchSize)
            .Select(offer => offer.Id).ToArrayAsync(cancellationToken);
        if (expiredOffers.Length > 0)
        {
            // A restored search can outlive its offer. Keep its cancellation guard and queue position.
            await database.QuickPlayTickets.Where(ticket => ticket.OfferId.HasValue && expiredOffers.Contains(ticket.OfferId.Value))
                .ExecuteUpdateAsync(update => update.SetProperty(ticket => ticket.PreviousOfferId, ticket => ticket.OfferId)
                    .SetProperty(ticket => ticket.OfferId, (Guid?)null), cancellationToken);
            await database.QuickPlayOffers.Where(offer => expiredOffers.Contains(offer.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return overdue.Length == BatchSize || deletedOutcomes == BatchSize || deletedCooldowns == BatchSize
            || deletedTickets == BatchSize || expiredOffers.Length == BatchSize;
    }
}
