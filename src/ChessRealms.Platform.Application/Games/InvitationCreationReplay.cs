namespace ChessRealms.Platform.Application.Games;

public static class InvitationCreationReplay
{
    private static readonly TimeSpan ReplayWindow = TimeSpan.FromMinutes(10);

    public static bool HasExpired(DateTimeOffset? createdAt, DateTimeOffset now) =>
        createdAt is null || createdAt <= now - ReplayWindow;
}
