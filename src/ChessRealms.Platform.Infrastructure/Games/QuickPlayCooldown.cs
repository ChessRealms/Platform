namespace ChessRealms.Platform.Infrastructure.Games;

internal sealed class QuickPlayCooldown(Guid playerId, DateTimeOffset until)
{
    public Guid PlayerId { get; private set; } = playerId;
    public DateTimeOffset Until { get; private set; } = until;

    internal void Renew(DateTimeOffset deadline) => Until = deadline;
}
