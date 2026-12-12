namespace ChessRealms.Platform.Infrastructure.Games;

internal enum QuickPlayCooldownOutcomeKind
{
    Declined,
    Missed
}

internal sealed class QuickPlayCooldownOutcome(Guid playerId, Guid offerId, QuickPlayCooldownOutcomeKind kind,
    DateTimeOffset occurredAt)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public Guid PlayerId { get; private set; } = playerId;
    public Guid OfferId { get; private set; } = offerId;
    public QuickPlayCooldownOutcomeKind Kind { get; private set; } = kind;
    public DateTimeOffset OccurredAt { get; private set; } = occurredAt;

    internal static DateTimeOffset Cutoff(DateTimeOffset now) => now - Window;
}
