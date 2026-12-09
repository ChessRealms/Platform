using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Application.Games;

public sealed class QuickPlayService(IQuickPlayStore store, IGamePlayerDirectory players, IGameRules rules)
{
    public Task<QuickPlayTicket?> ReadAsync(Guid playerId, Guid? ticketId, CancellationToken cancellationToken) =>
        store.ReadAsync(playerId, ticketId, cancellationToken);

    public async Task<(GameError Error, QuickPlayTicket? Ticket, Guid? ActiveGameId)> JoinAsync(Guid playerId, Guid requestId,
        Guid? previousTicketId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty || previousTicketId == Guid.Empty)
        {
            return (GameError.InvalidRequestId, null, null);
        }
        if (!await players.IsEligibleAsync(playerId, cancellationToken))
        {
            return (GameError.Forbidden, null, null);
        }

        (QuickPlayTicket? ticket, Guid? activeGameId) = await store.JoinAsync(playerId, requestId, previousTicketId,
            cancellationToken);
        return (ticket is null ? GameError.RevisionConflict : GameError.None, ticket, activeGameId);
    }

    public Task<QuickPlayTicket?> RenewAsync(Guid playerId, Guid ticketId, CancellationToken cancellationToken) =>
        store.ChangeAsync(playerId, ticketId, renew: true, observedOfferId: null, cancellationToken);

    public Task<QuickPlayTicket?> CancelAsync(Guid playerId, Guid ticketId, Guid? observedOfferId, CancellationToken cancellationToken) =>
        store.ChangeAsync(playerId, ticketId, renew: false, observedOfferId, cancellationToken);

    public Task<(QuickPlayTicket? Ticket, Game? NewGame)> RespondAsync(Guid playerId, Guid offerId, bool accept,
        CancellationToken cancellationToken) => store.RespondAsync(playerId, offerId, accept, rules.StartingPosition,
            cancellationToken);
}
