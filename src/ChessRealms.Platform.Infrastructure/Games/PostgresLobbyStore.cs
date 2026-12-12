using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Games;

internal sealed class PostgresLobbyStore(PlatformDbContext database, TimeProvider clock) : ILobbyStore
{
    public async Task<PrivateLobby?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        PrivateLobby? lobby = await database.PrivateLobbies.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id,
            cancellationToken);
        return lobby is not null && ClosedInvitationRetention.IsUnavailable(lobby, clock.GetUtcNow()) ? null : lobby;
    }

    public async Task<LobbyResult> CreateAsync(Guid playerId, Guid requestId, GameTimeControl? timeControl,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await PostgresInvitationQuota.LockCreatorAsync(database, playerId, cancellationToken);
        PrivateLobby? existing = await database.PrivateLobbies.AsNoTracking().SingleOrDefaultAsync(
            lobby => lobby.CreatorId == playerId && lobby.RequestId == requestId, cancellationToken);
        DateTimeOffset now = PostgresInvitationQuota.GetCreationTime(clock);
        if (existing is not null)
        {
            if (InvitationCreationReplay.HasExpired(existing.CreatedAt, now))
            {
                return new(GameError.InvitationCreationExpired);
            }
            return existing.TimeControl == timeControl
                ? new(GameError.None, existing) : new(GameError.CreationRequestConflict);
        }
        if (!GameRequestId.IsFresh(requestId, now))
        {
            return new(GameError.InvitationCreationExpired);
        }

        if (!await PostgresInvitationQuota.HasCapacityAsync(database, playerId, now, cancellationToken))
        {
            return new(GameError.InvitationLimitReached);
        }

        PrivateLobby lobby = new(playerId, requestId, now, timeControl);
        database.PrivateLobbies.Add(lobby);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(GameError.None, lobby, Created: true);
    }

    public Task<LobbyResult> JoinAsync(Guid id, GameParticipant player, string? guestName, long expectedRevision, GamePosition position,
        CancellationToken cancellationToken) =>
        ChangeAsync(id, (lobby, now, conflict) =>
        {
            GameError error = lobby.Join(player, guestName, expectedRevision, now, position, out Game? game, conflict);
            if (game is not null)
            {
                database.Games.Add(game);
            }
            return error;
        }, cancellationToken, player);

    public Task<LobbyResult> CancelAsync(Guid id, Guid playerId, long expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, (lobby, now, _) => lobby.Cancel(playerId, expectedRevision, now), cancellationToken);

    private async Task<LobbyResult> ChangeAsync(Guid id, Func<PrivateLobby, DateTimeOffset, GameError, GameError> change,
        CancellationToken cancellationToken, GameParticipant? joiner = null)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        PrivateLobby? lobby = await database.PrivateLobbies.FromSql($"""
            SELECT * FROM "PrivateLobbies" WHERE "Id" = {id} FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);
        if (lobby is null)
        {
            return new(GameError.NotFound);
        }
        long revision = lobby.Revision;
        if (joiner is not null && lobby.Status == LobbyStatus.Open)
        {
            await PostgresGameParticipation.LockChangesAsync(database, cancellationToken);
        }
        DateTimeOffset now = clock.GetUtcNow();
        if (ClosedInvitationRetention.IsUnavailable(lobby, now))
        {
            return new(GameError.NotFound);
        }
        (GameError conflict, QuickPlayTicket[] tickets) = joiner is { } player && lobby.Status == LobbyStatus.Open
            ? await PostgresGameParticipation.CheckStartAsync(database, GameParticipant.Account(lobby.CreatorId), player,
                canEndSearches: false, now, cancellationToken)
            : (GameError.None, []);
        GameError error = change(lobby, now, conflict);
        if (error != GameError.None)
        {
            return new(error);
        }

        if (joiner is not null && lobby.Revision != revision)
        {
            await PostgresGameParticipation.CompleteStartAsync(database, tickets, now, cancellationToken);
        }
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(GameError.None, lobby, Changed: lobby.Revision != revision);
    }
}
