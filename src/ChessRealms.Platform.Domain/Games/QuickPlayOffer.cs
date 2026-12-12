namespace ChessRealms.Platform.Domain.Games;

public enum QuickPlayOfferStatus
{
    Pending,
    Matched,
    Declined,
    Expired,
    Unavailable
}

public enum QuickPlayResponseKind
{
    Accepted,
    Declined,
    Missed
}

public sealed class QuickPlayOffer
{
    private static readonly TimeSpan ResponseWindow = TimeSpan.FromSeconds(20);

    private QuickPlayOffer() { }

    public QuickPlayOffer(QuickPlayTicket white, QuickPlayTicket black, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        WhitePlayerId = white.PlayerId;
        BlackPlayerId = black.PlayerId;
        Deadline = now + ResponseWindow;
        TracksCooldownMisses = true;
        white.Reserve(this, now);
        black.Reserve(this, now);
    }

    public Guid Id { get; private set; }
    public Guid WhitePlayerId { get; private set; }
    public Guid BlackPlayerId { get; private set; }
    public DateTimeOffset Deadline { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public QuickPlayOfferStatus Status { get; private set; }
    public QuickPlayResponseKind? WhiteResponse { get; private set; }
    public QuickPlayResponseKind? BlackResponse { get; private set; }
    public bool TracksCooldownMisses { get; private set; }
    public Guid? GameStartRequestedBy { get; private set; }

    public QuickPlayResponseKind? ResponseFor(Guid playerId) =>
        playerId == WhitePlayerId ? WhiteResponse : BlackResponse;

    public bool IsDue(DateTimeOffset now) => Status == QuickPlayOfferStatus.Pending && Deadline <= now;

    public Game? Accept(QuickPlayTicket white, QuickPlayTicket black, Guid playerId,
        Func<GamePosition> startingPosition, DateTimeOffset now)
    {
        SetResponse(playerId, QuickPlayResponseKind.Accepted);
        if (WhiteResponse != QuickPlayResponseKind.Accepted || BlackResponse != QuickPlayResponseKind.Accepted)
        {
            return null;
        }

        Game game = Game.StartActive(GameParticipant.Account(white.PlayerId), GameParticipant.Account(black.PlayerId),
            startingPosition(), now, GameCreationOrigin.QuickPlay, GameTimeControl.Blitz5);
        white.Match(game.Id, now);
        black.Match(game.Id, now);
        Close(QuickPlayOfferStatus.Matched, now);
        return game;
    }

    public void Decline(QuickPlayTicket declining, QuickPlayTicket other, DateTimeOffset now)
    {
        SetResponse(declining.PlayerId, QuickPlayResponseKind.Declined);
        declining.LeaveOffer(now);
        other.Resume(now);
        Close(QuickPlayOfferStatus.Declined, now);
    }

    public void DeclineRestoredSearch(QuickPlayTicket ticket, DateTimeOffset now)
    {
        if (ticket.OfferId == Id && ticket.StatusAt(now) == QuickPlayStatus.Waiting && ResponseFor(ticket.PlayerId) is null)
        {
            SetResponse(ticket.PlayerId, QuickPlayResponseKind.Declined);
            ticket.Cancel(now);
        }
    }

    public void Expire(QuickPlayTicket white, QuickPlayTicket black, DateTimeOffset now)
    {
        ResolveTimeout(white, now);
        ResolveTimeout(black, now);
        Close(QuickPlayOfferStatus.Expired, Deadline);
    }

    public void ReleaseUnavailable(QuickPlayTicket white, QuickPlayTicket black, IReadOnlySet<Guid> playing, DateTimeOffset now)
    {
        Release(white, playing, now);
        Release(black, playing, now);
        Close(QuickPlayOfferStatus.Unavailable, now);
    }

    private void ResolveTimeout(QuickPlayTicket ticket, DateTimeOffset now)
    {
        if (ResponseFor(ticket.PlayerId) == QuickPlayResponseKind.Accepted)
        {
            // The heartbeat window starts at expiry, even if recovery runs later.
            ticket.Resume(Deadline);
            ticket.MarkExpired(now);
        }
        else
        {
            if (GameStartRequestedBy != ticket.PlayerId)
            {
                SetResponse(ticket.PlayerId, QuickPlayResponseKind.Missed);
            }
            ticket.MissOffer(Deadline);
        }
    }

    private static void Release(QuickPlayTicket ticket, IReadOnlySet<Guid> playing, DateTimeOffset now)
    {
        if (playing.Contains(ticket.PlayerId))
        {
            ticket.LeaveOffer(now);
        }
        else
        {
            ticket.Resume(now);
        }
    }

    private void Close(QuickPlayOfferStatus status, DateTimeOffset at)
    {
        Status = status;
        ClosedAt = at;
        GameStartRequestedBy = null;
    }

    private void SetResponse(Guid playerId, QuickPlayResponseKind response)
    {
        if (playerId == WhitePlayerId)
        {
            WhiteResponse = response;
        }
        else
        {
            BlackResponse = response;
        }
    }
}
