using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Application.Games;

public interface IGameStore
{
    Task<Game?> FindAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<GameMoveTiming>> ReadMoveTimingsAsync(Guid gameId, CancellationToken cancellationToken);
    Task<GameBoardSnapshot?> ReadBoardAsync(Guid id, GameParticipant player, long? afterRevision, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> ListDueAsync(Guid playerId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<Game?> FindByCreationRequestAsync(Guid creatorId, Guid requestId, CancellationToken cancellationToken);
    Task<IReadOnlyList<GameListItem>> ListAsync(Guid playerId, GameListFilter filter, Guid? before, int limit,
        CancellationToken cancellationToken);
    Task<CreateGameResult> CreateAsync(Guid creatorId, Guid opponentId, GamePosition startingPosition, Guid? requestId,
        CancellationToken cancellationToken, GameTimeControl? timeControl = null);
    Task<GameOperationResult> AcceptInvitationAsync(Guid gameId, GameParticipant player, long expectedRevision,
        CancellationToken cancellationToken);
    Task<GameOperationResult> ChangeLockedAsync(Guid gameId, GameParticipant player, Func<Game, DateTimeOffset, GameError> change,
        CancellationToken cancellationToken);
    Task<GameOperationResult> PlayAsync(Guid gameId, GameParticipant player, Func<Game, DateTimeOffset, (GameError Error, GameMoveTiming? Timing)> play,
        CancellationToken cancellationToken);
    Task<GameOperationResult> AcceptRematchAsync(Guid gameId, GameParticipant player, long expectedRevision, Func<GamePosition> startingPosition,
        CancellationToken cancellationToken);
}
