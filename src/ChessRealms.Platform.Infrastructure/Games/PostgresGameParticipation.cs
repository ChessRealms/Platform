using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

internal static class PostgresGameParticipation
{
    private const int LockNamespace = 74031;
    private const int LockKey = 1;

    // Game starts and Quick Play changes must hold the same transaction lock.
    // Commands that also lock an existing game or lobby row take that row lock first.
    internal static Task LockChangesAsync(PlatformDbContext database, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LockNamespace}, {LockKey})", cancellationToken);

    internal static Task LockSessionAsync(PlatformDbContext database, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({LockNamespace}, {LockKey})", cancellationToken);

    internal static Task UnlockSessionAsync(PlatformDbContext database) =>
        database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({LockNamespace}, {LockKey})", CancellationToken.None);

    internal static IQueryable<Game> ActiveGames(PlatformDbContext database) =>
        database.Games.Where(game => game.Status == GameStatus.Active);

    internal static async Task<(GameError Conflict, QuickPlayTicket[] Tickets)> CheckStartAsync(PlatformDbContext database,
        GameParticipant first, GameParticipant second, bool canEndSearches, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool playing = await ActiveGames(database).AnyAsync(game =>
            (game.WhitePlayerId == first.Id && game.WhitePlayerKind == first.Kind)
            || (game.BlackPlayerId == first.Id && game.BlackPlayerKind == first.Kind)
            || (game.WhitePlayerId == second.Id && game.WhitePlayerKind == second.Kind)
            || (game.BlackPlayerId == second.Id && game.BlackPlayerKind == second.Kind), cancellationToken);
        if (playing)
        {
            return (GameError.PlayerAlreadyPlaying, []);
        }

        Guid[] accounts = new[] { first, second }.Where(participant => !participant.IsGuest)
            .Select(participant => participant.Id).ToArray();
        QuickPlayTicket[] tickets = await database.QuickPlayTickets.Include(ticket => ticket.Offer)
            .Where(ticket => accounts.Contains(ticket.PlayerId)
                && (ticket.Status == QuickPlayStatus.Waiting || ticket.Status == QuickPlayStatus.Offered))
            .ToArrayAsync(cancellationToken);
        if (tickets.Any(ticket => ticket.ParticipationAt(now) == QuickPlayStatus.Offered))
        {
            return (GameError.PlayerReserved, tickets);
        }
        if (!canEndSearches && tickets.Any(ticket => ticket.ParticipationAt(now) == QuickPlayStatus.Waiting))
        {
            return (GameError.PlayerSearching, tickets);
        }
        return (GameError.None, tickets);
    }

    internal static async Task CompleteStartAsync(PlatformDbContext database, QuickPlayTicket[] tickets,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (QuickPlayTicket ticket in tickets)
        {
            await ResolveDueOfferAsync(database, ticket.Offer, now, cancellationToken);
            // A successful lobby join or rematch has no waiting tickets to close.
            ticket.Cancel(now);
        }
    }

    internal static async Task ResolveDueOfferAsync(PlatformDbContext database, QuickPlayOffer? offer, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (offer?.IsDue(now) == true)
        {
            (QuickPlayTicket white, QuickPlayTicket black) = await LoadOfferTicketsAsync(database, offer, cancellationToken);
            offer.Expire(white, black, now);
            if (offer.TracksCooldownMisses && offer.Deadline > QuickPlayCooldownOutcome.Cutoff(now))
            {
                foreach (Guid playerId in new[] { offer.WhitePlayerId, offer.BlackPlayerId })
                {
                    if (offer.ResponseFor(playerId) == QuickPlayResponseKind.Missed)
                    {
                        await PostgresQuickPlayCooldown.RecordAsync(database, playerId, offer.Id, QuickPlayCooldownOutcomeKind.Missed,
                            offer.Deadline, now, cancellationToken);
                    }
                }
            }
        }
    }

    internal static async Task<(QuickPlayTicket White, QuickPlayTicket Black)> LoadOfferTicketsAsync(PlatformDbContext database,
        QuickPlayOffer offer, CancellationToken cancellationToken)
    {
        QuickPlayTicket[] tickets = await database.QuickPlayTickets.Where(ticket => ticket.OfferId == offer.Id)
            .ToArrayAsync(cancellationToken);
        return (tickets.Single(ticket => ticket.PlayerId == offer.WhitePlayerId),
            tickets.Single(ticket => ticket.PlayerId == offer.BlackPlayerId));
    }
}
