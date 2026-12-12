using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Application.Games;

public sealed record QuickPlayJoinResult(GameError Error, QuickPlayTicket? Ticket = null, Guid? ActiveGameId = null,
    DateTimeOffset? CooldownUntil = null);
