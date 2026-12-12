using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Application.Games;

public interface IQuickPlayStore
{
    Task<QuickPlayTicket?> ReadAsync(Guid playerId, Guid? ticketId, CancellationToken cancellationToken);
    Task<DateTimeOffset?> ReadCooldownAsync(Guid playerId, CancellationToken cancellationToken);
    Task<QuickPlayJoinResult> JoinAsync(Guid playerId, Guid requestId, Guid? previousTicketId, CancellationToken cancellationToken);
    Task<QuickPlayTicket?> ChangeAsync(Guid playerId, Guid ticketId, bool renew, Guid? observedOfferId,
        CancellationToken cancellationToken);
    Task<(QuickPlayTicket? Ticket, Game? NewGame)> RespondAsync(Guid playerId, Guid offerId, bool accept,
        Func<GamePosition> startingPosition, CancellationToken cancellationToken);
}
