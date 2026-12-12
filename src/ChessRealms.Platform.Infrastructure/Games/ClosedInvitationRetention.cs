using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Infrastructure.Games;

internal static class ClosedInvitationRetention
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    internal static DateTimeOffset Cutoff(DateTimeOffset now) => now - Window;

    internal static bool IsUnavailable(Game game, DateTimeOffset now) =>
        game.CreationOrigin == GameCreationOrigin.DirectInvitation && game.StartedAt is null
        && game.Status is GameStatus.Pending or GameStatus.Declined or GameStatus.Cancelled or GameStatus.Expired
        && (game.InvitationClosedAt ?? game.InvitationExpiresAt) <= Cutoff(now);

    internal static bool IsUnavailable(PrivateLobby lobby, DateTimeOffset now) =>
        lobby.GameId is null && lobby.Status is LobbyStatus.Open or LobbyStatus.Cancelled or LobbyStatus.Expired
        && (lobby.ClosedAt ?? lobby.ExpiresAt) <= Cutoff(now);
}
