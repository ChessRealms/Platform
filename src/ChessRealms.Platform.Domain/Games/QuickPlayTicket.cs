namespace ChessRealms.Platform.Domain.Games;

public sealed class QuickPlayTicket
{
    private static readonly TimeSpan Presence = TimeSpan.FromSeconds(45);

    private QuickPlayTicket() { }

    public QuickPlayTicket(Guid playerId, Guid id, DateTimeOffset now)
    {
        PlayerId = playerId;
        Id = id;
        EnqueuedAt = now;
        ExpiresAt = now + Presence;
    }

    public Guid PlayerId { get; private set; }
    public Guid Id { get; private set; }
    public long Sequence { get; private set; }
    public DateTimeOffset EnqueuedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public QuickPlayStatus Status { get; private set; }
    public Guid? GameId { get; private set; }
    public Guid? OfferId { get; private set; }
    public QuickPlayOffer? Offer { get; private set; }

    public QuickPlayStatus StatusAt(DateTimeOffset now) =>
        Status == QuickPlayStatus.Waiting && ExpiresAt <= now ? QuickPlayStatus.Expired : Status;

    public QuickPlayStatus ParticipationAt(DateTimeOffset now)
    {
        if (Offer is { } offer && Status == QuickPlayStatus.Offered && offer.IsDue(now))
        {
            return offer.ResponseFor(PlayerId) == QuickPlayResponseKind.Accepted && offer.Deadline + Presence > now
                ? QuickPlayStatus.Waiting : QuickPlayStatus.Expired;
        }
        return StatusAt(now);
    }

    public void Renew(DateTimeOffset now)
    {
        Status = StatusAt(now);
        if (Status == QuickPlayStatus.Waiting && now + Presence > ExpiresAt)
        {
            ExpiresAt = now + Presence;
        }
    }

    public void Cancel(DateTimeOffset now)
    {
        Status = StatusAt(now);
        if (Status == QuickPlayStatus.Waiting)
        {
            Status = QuickPlayStatus.Cancelled;
        }
    }

    public void MarkExpired(DateTimeOffset now) => Status = StatusAt(now);

    internal void Reserve(QuickPlayOffer offer, DateTimeOffset now)
    {
        if (StatusAt(now) != QuickPlayStatus.Waiting)
        {
            throw new InvalidOperationException("Only a waiting ticket can be reserved.");
        }
        Offer = offer;
        OfferId = offer.Id;
        Status = QuickPlayStatus.Offered;
    }

    internal void Resume(DateTimeOffset now)
    {
        Status = QuickPlayStatus.Waiting;
        ExpiresAt = now + Presence;
    }

    internal void LeaveOffer() => Status = QuickPlayStatus.Cancelled;

    internal void MissOffer() => Status = QuickPlayStatus.Expired;

    internal void Match(Guid gameId)
    {
        Status = QuickPlayStatus.Matched;
        GameId = gameId;
    }
}
