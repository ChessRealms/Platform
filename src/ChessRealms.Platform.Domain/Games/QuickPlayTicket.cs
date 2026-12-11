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
    public DateTimeOffset? ClosedAt { get; private set; }
    public QuickPlayStatus Status { get; private set; }
    public Guid? GameId { get; private set; }
    public Guid? OfferId { get; private set; }
    public Guid? PreviousOfferId { get; private set; }
    public QuickPlayOffer? Offer { get; private set; }
    public Guid? ObservedOfferId => OfferId ?? PreviousOfferId;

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
        MarkExpired(now);
        if (Status == QuickPlayStatus.Waiting && now + Presence > ExpiresAt)
        {
            ExpiresAt = now + Presence;
        }
    }

    public void Cancel(DateTimeOffset now)
    {
        MarkExpired(now);
        if (Status == QuickPlayStatus.Waiting)
        {
            Close(QuickPlayStatus.Cancelled, now);
        }
    }

    public void MarkExpired(DateTimeOffset now)
    {
        if (Status == QuickPlayStatus.Waiting && ExpiresAt <= now)
        {
            Close(QuickPlayStatus.Expired, ExpiresAt);
        }
    }

    internal void Reserve(QuickPlayOffer offer, DateTimeOffset now)
    {
        if (StatusAt(now) != QuickPlayStatus.Waiting)
        {
            throw new InvalidOperationException("Only a waiting ticket can be reserved.");
        }
        Offer = offer;
        OfferId = offer.Id;
        PreviousOfferId = null;
        Status = QuickPlayStatus.Offered;
    }

    internal void Resume(DateTimeOffset now)
    {
        Status = QuickPlayStatus.Waiting;
        ExpiresAt = now + Presence;
    }

    internal void LeaveOffer(DateTimeOffset now) => Close(QuickPlayStatus.Cancelled, now);

    internal void MissOffer(DateTimeOffset deadline) => Close(QuickPlayStatus.Expired, deadline);

    internal void Match(Guid gameId, DateTimeOffset now)
    {
        Close(QuickPlayStatus.Matched, now);
        GameId = gameId;
    }

    private void Close(QuickPlayStatus status, DateTimeOffset at)
    {
        Status = status;
        ClosedAt = at;
    }
}
