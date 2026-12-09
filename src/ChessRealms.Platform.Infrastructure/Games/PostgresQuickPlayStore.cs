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
        QuickPlayTicket? ticket = await ReadQuery(playerId, ticketId).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (ticket?.Offer?.IsDue(clock.GetUtcNow()) != true)
        {
            return ticket;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockQueueAsync(cancellationToken);
        ticket = await ReadQuery(playerId, ticketId).FirstOrDefaultAsync(cancellationToken);
        await ResolveDueOfferAsync(ticket?.Offer, clock.GetUtcNow(), cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }

    public async Task<(QuickPlayTicket? Ticket, Guid? ActiveGameId)> JoinAsync(Guid playerId, Guid requestId,
        Guid? previousTicketId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockQueueAsync(cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();

        await ResolveDueOffersAsync(now, cancellationToken);
        QuickPlayTicket? current = await ReadQuery(playerId, null).FirstOrDefaultAsync(cancellationToken);
        QuickPlayTicket? existing = await ReadQuery(playerId, requestId).FirstOrDefaultAsync(cancellationToken);
        Guid? activeGameId = null;
        if (existing is not null)
        {
            current = existing;
        }
        else
        {
            Guid? playing = await ActiveGames()
                .Where(game => (game.WhitePlayerId == playerId && game.WhitePlayerKind == GameParticipantKind.Account)
                    || (game.BlackPlayerId == playerId && game.BlackPlayerKind == GameParticipantKind.Account))
                .OrderByDescending(game => game.CreatedAt).ThenBy(game => game.Id)
                .Select(game => (Guid?)game.Id).FirstOrDefaultAsync(cancellationToken);

            if (playing is not null)
            {
                activeGameId = current?.GameId == playing ? null : playing;
            }
            else if (current?.StatusAt(now) is not (QuickPlayStatus.Waiting or QuickPlayStatus.Offered)
                && current?.Id == previousTicketId)
            {
                current?.MarkExpired(now);
                await database.SaveChangesAsync(cancellationToken);

                current = new QuickPlayTicket(playerId, requestId, now);
                database.QuickPlayTickets.Add(current);
                await database.SaveChangesAsync(cancellationToken);
                await ReserveNextPairAsync(now, cancellationToken);
            }
            // A delayed request otherwise returns the state another tab already reached.
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (current, activeGameId);
    }

    public async Task<QuickPlayTicket?> ChangeAsync(Guid playerId, Guid ticketId, bool renew, Guid? observedOfferId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockQueueAsync(cancellationToken);
        QuickPlayTicket? ticket = await ReadQuery(playerId, ticketId).FirstOrDefaultAsync(cancellationToken);
        if (ticket is null)
        {
            return null;
        }

        DateTimeOffset now = clock.GetUtcNow();
        await ResolveDueOfferAsync(ticket.Offer, now, cancellationToken);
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
        else if (ticket.OfferId == observedOfferId)
        {
            // A pre-reservation click cannot cancel a search restored after that reservation.
            ticket.Cancel(now);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }

    public async Task<(QuickPlayTicket? Ticket, Game? NewGame)> RespondAsync(Guid playerId, Guid offerId, bool accept,
        Func<GamePosition> startingPosition, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockQueueAsync(cancellationToken);
        QuickPlayOffer? offer = await database.QuickPlayOffers.SingleOrDefaultAsync(item =>
            item.Id == offerId && (item.WhitePlayerId == playerId || item.BlackPlayerId == playerId), cancellationToken);
        if (offer is null)
        {
            return (null, null);
        }

        DateTimeOffset now = clock.GetUtcNow();
        await ResolveDueOfferAsync(offer, now, cancellationToken);
        QuickPlayTicket? current = await ReadQuery(playerId, null).FirstOrDefaultAsync(cancellationToken);
        await ResolveDueOfferAsync(current?.Offer, now, cancellationToken);
        Game? game = null;

        if (offer.Status == QuickPlayOfferStatus.Matched)
        {
            // A retry can recover this game even if the account has since entered a new search.
            current = await ReadQuery(playerId, null).SingleAsync(ticket => ticket.OfferId == offerId, cancellationToken);
        }
        else if (offer.Status == QuickPlayOfferStatus.Pending && offer.ResponseFor(playerId) is null)
        {
            (QuickPlayTicket white, QuickPlayTicket black) = await LoadOfferTicketsAsync(offer, cancellationToken);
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

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (current, game);
    }

    private async Task ReserveNextPairAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IQueryable<Game> activeGames = ActiveGames();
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
            await ResolveDueOfferAsync(offer, now, cancellationToken);
        }
        await database.SaveChangesAsync(cancellationToken);
    }

    private async Task ResolveDueOfferAsync(QuickPlayOffer? offer, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (offer?.IsDue(now) == true)
        {
            (QuickPlayTicket white, QuickPlayTicket black) = await LoadOfferTicketsAsync(offer, cancellationToken);
            offer.Expire(white, black, now);
        }
    }

    private async Task<(QuickPlayTicket White, QuickPlayTicket Black)> LoadOfferTicketsAsync(QuickPlayOffer offer,
        CancellationToken cancellationToken)
    {
        QuickPlayTicket[] tickets = await database.QuickPlayTickets.Where(ticket => ticket.OfferId == offer.Id)
            .ToArrayAsync(cancellationToken);
        return (tickets.Single(ticket => ticket.PlayerId == offer.WhitePlayerId),
            tickets.Single(ticket => ticket.PlayerId == offer.BlackPlayerId));
    }

    private async Task<HashSet<Guid>> FindPlayingAsync(QuickPlayOffer offer, CancellationToken cancellationToken)
    {
        Guid[] players = [offer.WhitePlayerId, offer.BlackPlayerId];
        IQueryable<Game> active = ActiveGames();
        Guid[] playing = await active.Where(game => game.WhitePlayerKind == GameParticipantKind.Account && players.Contains(game.WhitePlayerId))
            .Select(game => game.WhitePlayerId)
            .Union(active.Where(game => game.BlackPlayerKind == GameParticipantKind.Account && players.Contains(game.BlackPlayerId))
                .Select(game => game.BlackPlayerId))
            .ToArrayAsync(cancellationToken);
        return [.. playing];
    }

    private IQueryable<Game> ActiveGames() => database.Games.Where(game => game.Status == GameStatus.Active);

    private IQueryable<QuickPlayTicket> ReadQuery(Guid playerId, Guid? ticketId)
    {
        var tickets = database.QuickPlayTickets.Include(ticket => ticket.Offer).Where(ticket => ticket.PlayerId == playerId);
        return ticketId is Guid id
            ? tickets.Where(ticket => ticket.Id == id)
            : tickets.OrderByDescending(ticket => ticket.Sequence);
    }

    private Task LockQueueAsync(CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(74031, 1)", cancellationToken);
}
