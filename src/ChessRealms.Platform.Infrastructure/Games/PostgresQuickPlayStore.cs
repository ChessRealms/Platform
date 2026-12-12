using System.Data;
using System.Security.Cryptography;

using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

internal sealed class PostgresQuickPlayStore(PlatformDbContext database, TimeProvider clock) : IQuickPlayStore
{
    public async Task<QuickPlayTicket?> ReadAsync(Guid playerId, Guid? ticketId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        QuickPlayTicket? ticket = await RetainedTickets(playerId, ticketId, QuickPlayRetention.Cutoff(now))
            .AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (ticket?.Offer?.IsDue(now) != true)
        {
            return ticket;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        now = clock.GetUtcNow();
        DateTimeOffset cutoff = QuickPlayRetention.Cutoff(now);
        ticket = await RetainedTickets(playerId, ticketId, cutoff).FirstOrDefaultAsync(cancellationToken);
        await PostgresGameParticipation.ResolveDueOfferAsync(database, ticket?.Offer, now, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ticket is not null && IsRetained(ticket, cutoff) ? ticket : null;
    }

    public Task<DateTimeOffset?> ReadCooldownAsync(Guid playerId, CancellationToken cancellationToken) =>
        database.QuickPlayCooldowns.Where(cooldown => cooldown.PlayerId == playerId)
            .Select(cooldown => (DateTimeOffset?)cooldown.Until).SingleOrDefaultAsync(cancellationToken);

    public async Task<QuickPlayJoinResult> JoinAsync(Guid playerId, Guid requestId,
        Guid? previousTicketId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = QuickPlayRetention.Cutoff(now);
        QuickPlayTicket? existing = await RetainedTickets(playerId, requestId, cutoff).FirstOrDefaultAsync(cancellationToken);
        if (existing is null && !GameRequestId.IsFresh(requestId, now))
        {
            return new(GameError.QuickPlayJoinExpired);
        }

        await ResolveDueOffersAsync(now, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return IsRetained(existing, cutoff) ? new(GameError.None, existing) : new(GameError.QuickPlayJoinExpired);
        }

        QuickPlayTicket? latest = await ReadQuery(playerId, null).FirstOrDefaultAsync(cancellationToken);
        QuickPlayTicket? current = latest is not null && IsRetained(latest, cutoff) ? latest : null;
        Guid? playing = await PostgresGameParticipation.ActiveGames(database)
            .Where(game => (game.WhitePlayerId == playerId && game.WhitePlayerKind == GameParticipantKind.Account)
                || (game.BlackPlayerId == playerId && game.BlackPlayerKind == GameParticipantKind.Account))
            .OrderByDescending(game => game.CreatedAt).ThenBy(game => game.Id)
            .Select(game => (Guid?)game.Id).FirstOrDefaultAsync(cancellationToken);

        if (playing is null && current?.StatusAt(now) is not (QuickPlayStatus.Waiting or QuickPlayStatus.Offered))
        {
            DateTimeOffset? cooldownUntil = await PostgresQuickPlayCooldown.EvaluateAsync(database, playerId, now, cancellationToken);
            if (cooldownUntil is not null)
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(GameError.QuickPlayCooldown, CooldownUntil: cooldownUntil);
            }

            if (current?.Id == previousTicketId)
            {
                // An expired waiting row can still occupy the unique search slot until cleanup.
                latest?.MarkExpired(now);
                await database.SaveChangesAsync(cancellationToken);

                current = new QuickPlayTicket(playerId, requestId, now);
                database.QuickPlayTickets.Add(current);
                await database.SaveChangesAsync(cancellationToken);
                await ReserveNextPairAsync(now, cancellationToken);
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(current is null ? GameError.RevisionConflict : GameError.None, current,
            current?.GameId == playing ? null : playing);
    }

    public async Task<QuickPlayTicket?> ChangeAsync(Guid playerId, Guid ticketId, bool renew, Guid? observedOfferId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = QuickPlayRetention.Cutoff(now);
        QuickPlayTicket? ticket = await RetainedTickets(playerId, ticketId, cutoff).FirstOrDefaultAsync(cancellationToken);
        if (ticket is null)
        {
            return null;
        }

        await PostgresGameParticipation.ResolveDueOfferAsync(database, ticket.Offer, now, cancellationToken);
        if (renew)
        {
            ticket.Renew(now);
            if (ticket.Status == QuickPlayStatus.Waiting)
            {
                await ResolveDueOffersAsync(now, cancellationToken);
                // Declines and expirations can put tickets back in the queue without a new join.
                await ReserveNextPairAsync(now, cancellationToken);
            }
        }
        else if (ticket.ObservedOfferId == observedOfferId)
        {
            // A pre-reservation click cannot cancel a search restored after that reservation.
            ticket.Cancel(now);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IsRetained(ticket, cutoff) ? ticket : null;
    }

    public async Task<(QuickPlayTicket? Ticket, Game? NewGame)> RespondAsync(Guid playerId, Guid offerId, bool accept,
        Func<GamePosition> startingPosition, CancellationToken cancellationToken)
    {
        if (!accept)
        {
            return await RespondAsync(playerId, offerId, accept, startingPosition, null, cancellationToken);
        }

        // Keep the same participation lock across the durable observation and the game-start transaction.
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await PostgresGameParticipation.LockSessionAsync(database, cancellationToken);
            DateTimeOffset observedAt = clock.GetUtcNow();
            await database.QuickPlayOffers.Where(offer => offer.Id == offerId && offer.Status == QuickPlayOfferStatus.Pending
                && offer.Deadline > observedAt && offer.GameStartRequestedBy == null
                && ((offer.WhitePlayerId == playerId && offer.WhiteResponse == null && offer.BlackResponse == QuickPlayResponseKind.Accepted)
                    || (offer.BlackPlayerId == playerId && offer.BlackResponse == null && offer.WhiteResponse == QuickPlayResponseKind.Accepted)))
                .ExecuteUpdateAsync(set => set.SetProperty(offer => offer.GameStartRequestedBy, playerId), cancellationToken);
            return await RespondAsync(playerId, offerId, accept, startingPosition, observedAt, cancellationToken);
        }
        finally
        {
            try
            {
                if (database.Database.GetDbConnection().State == ConnectionState.Open)
                {
                    await PostgresGameParticipation.UnlockSessionAsync(database);
                }
            }
            finally
            {
                await database.Database.CloseConnectionAsync();
            }
        }
    }

    private async Task<(QuickPlayTicket? Ticket, Game? NewGame)> RespondAsync(Guid playerId, Guid offerId, bool accept,
        Func<GamePosition> startingPosition, DateTimeOffset? observedAt, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        if (observedAt is null)
        {
            await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        }
        DateTimeOffset now = observedAt ?? clock.GetUtcNow();
        DateTimeOffset cutoff = QuickPlayRetention.Cutoff(now);
        QuickPlayOffer? offer = await database.QuickPlayOffers.SingleOrDefaultAsync(item =>
            item.Id == offerId && (item.WhitePlayerId == playerId || item.BlackPlayerId == playerId)
            && (item.ClosedAt == null || item.ClosedAt > cutoff), cancellationToken);
        if (offer is null)
        {
            return (null, null);
        }

        await PostgresGameParticipation.ResolveDueOfferAsync(database, offer, now, cancellationToken);
        if (offer.ClosedAt <= cutoff)
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (null, null);
        }

        QuickPlayTicket? current = await RetainedTickets(playerId, null, cutoff).FirstOrDefaultAsync(cancellationToken);
        await PostgresGameParticipation.ResolveDueOfferAsync(database, current?.Offer, now, cancellationToken);
        Game? game = null;
        bool unanswered = offer.ResponseFor(playerId) is null;

        if (offer.Status == QuickPlayOfferStatus.Matched)
        {
            // A retry can recover this game even if the account has since entered a new search.
            current = await ReadQuery(playerId, null).SingleAsync(ticket => ticket.OfferId == offerId, cancellationToken);
        }
        else if (offer.Status == QuickPlayOfferStatus.Pending && unanswered)
        {
            (QuickPlayTicket white, QuickPlayTicket black) = await PostgresGameParticipation.LoadOfferTicketsAsync(database, offer, cancellationToken);
            QuickPlayTicket own = playerId == white.PlayerId ? white : black;
            QuickPlayTicket other = playerId == white.PlayerId ? black : white;
            if (accept)
            {
                HashSet<Guid> playing = offer.ResponseFor(other.PlayerId) == QuickPlayResponseKind.Accepted
                    ? await FindPlayingAsync(offer, cancellationToken)
                    : [];
                if (playing.Count == 0)
                {
                    game = offer.Accept(white, black, playerId, startingPosition, now);
                    if (game is not null)
                    {
                        database.Games.Add(game);
                    }
                }
                else
                {
                    offer.ReleaseUnavailable(white, black, playing, now);
                }
            }
            else
            {
                offer.Decline(own, other, now);
            }
        }
        else if (!accept && current is not null && offer.Status == QuickPlayOfferStatus.Declined)
        {
            offer.DeclineRestoredSearch(current, now);
        }

        if (unanswered && offer.ResponseFor(playerId) == QuickPlayResponseKind.Declined)
        {
            await PostgresQuickPlayCooldown.RecordAsync(database, playerId, offer.Id, QuickPlayCooldownOutcomeKind.Declined,
                now, now, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (current is not null && IsRetained(current, cutoff) ? current : null, game);
    }

    private async Task ReserveNextPairAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IQueryable<Game> activeGames = PostgresGameParticipation.ActiveGames(database);
        QuickPlayTicket[] tickets = await database.QuickPlayTickets
            .Where(ticket => ticket.Status == QuickPlayStatus.Waiting && ticket.ExpiresAt > now
                && !activeGames.Any(game => (game.WhitePlayerId == ticket.PlayerId && game.WhitePlayerKind == GameParticipantKind.Account)
                    || (game.BlackPlayerId == ticket.PlayerId && game.BlackPlayerKind == GameParticipantKind.Account)))
            .OrderBy(ticket => ticket.Sequence).Take(2).ToArrayAsync(cancellationToken);
        if (tickets.Length == 2)
        {
            int white = RandomNumberGenerator.GetInt32(2);
            database.QuickPlayOffers.Add(new QuickPlayOffer(tickets[white], tickets[1 - white], now));
        }
    }

    private async Task ResolveDueOffersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        QuickPlayOffer[] offers = await database.QuickPlayOffers
            .Where(offer => offer.Status == QuickPlayOfferStatus.Pending && offer.Deadline <= now)
            .ToArrayAsync(cancellationToken);
        foreach (QuickPlayOffer offer in offers)
        {
            await PostgresGameParticipation.ResolveDueOfferAsync(database, offer, now, cancellationToken);
        }
        await database.SaveChangesAsync(cancellationToken);
    }

    private async Task<HashSet<Guid>> FindPlayingAsync(QuickPlayOffer offer, CancellationToken cancellationToken)
    {
        Guid[] players = [offer.WhitePlayerId, offer.BlackPlayerId];
        IQueryable<Game> active = PostgresGameParticipation.ActiveGames(database);
        Guid[] playing = await active.Where(game => game.WhitePlayerKind == GameParticipantKind.Account && players.Contains(game.WhitePlayerId))
            .Select(game => game.WhitePlayerId)
            .Union(active.Where(game => game.BlackPlayerKind == GameParticipantKind.Account && players.Contains(game.BlackPlayerId))
                .Select(game => game.BlackPlayerId))
            .ToArrayAsync(cancellationToken);
        return [.. playing];
    }

    private IQueryable<QuickPlayTicket> ReadQuery(Guid playerId, Guid? ticketId)
    {
        var tickets = database.QuickPlayTickets.Include(ticket => ticket.Offer).Where(ticket => ticket.PlayerId == playerId);
        return ticketId is Guid id
            ? tickets.Where(ticket => ticket.Id == id)
            : tickets.OrderByDescending(ticket => ticket.Sequence);
    }

    private IQueryable<QuickPlayTicket> RetainedTickets(Guid playerId, Guid? ticketId, DateTimeOffset cutoff) =>
        ReadQuery(playerId, ticketId).Where(ticket => ticket.ClosedAt > cutoff
            || (ticket.ClosedAt == null && (ticket.Status != QuickPlayStatus.Waiting || ticket.ExpiresAt > cutoff)));

    private static bool IsRetained(QuickPlayTicket ticket, DateTimeOffset cutoff) =>
        ticket.ClosedAt is { } closedAt ? closedAt > cutoff
            : ticket.Status != QuickPlayStatus.Waiting || ticket.ExpiresAt > cutoff;
}
