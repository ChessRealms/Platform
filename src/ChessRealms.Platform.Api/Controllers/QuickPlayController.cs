using System.Globalization;

using ChessRealms.Platform.Api.Realtime;
using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChessRealms.Platform.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/quick-play")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class QuickPlayController(QuickPlayService quickPlay, TimeProvider clock, GameNotifications notifications) : ControllerBase
{
    private const string ServerTimeHeader = "X-Quick-Play-Server-Time";
    private const string CooldownHeader = "X-Quick-Play-Cooldown-Until";

    [HttpGet]
    public async Task<ActionResult<QuickPlayResponse>> Current(CancellationToken cancellationToken)
    {
        Guid playerId = PlayerId();
        QuickPlayTicket? ticket = await quickPlay.ReadAsync(playerId, null, cancellationToken);
        DateTimeOffset? cooldownUntil = await quickPlay.ReadCooldownAsync(playerId, cancellationToken);
        SetTimingHeaders(clock.GetUtcNow(), cooldownUntil);
        return ticket is null ? NoContent() : ResponseFor(ticket);
    }

    [HttpGet("{ticketId:guid}")]
    public async Task<ActionResult<QuickPlayResponse>> Get(Guid ticketId, CancellationToken cancellationToken) =>
        ResponseFor(await quickPlay.ReadAsync(PlayerId(), ticketId, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<QuickPlayResponse>> Join(JoinQuickPlayRequest request, CancellationToken cancellationToken)
    {
        QuickPlayJoinResult result = await quickPlay.JoinAsync(PlayerId(), request.RequestId,
            request.PreviousTicketId, cancellationToken);
        if (result.ActiveGameId is Guid gameId)
        {
            return Conflict(new { code = "AlreadyPlaying", gameId });
        }
        if (result.CooldownUntil is { } cooldownUntil)
        {
            DateTimeOffset now = clock.GetUtcNow();
            SetTimingHeaders(now, cooldownUntil);
            int retryAfter = Math.Max(0, (int)Math.Ceiling((cooldownUntil - now).TotalSeconds));
            Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
            return StatusCode(StatusCodes.Status429TooManyRequests, new { code = nameof(GameError.QuickPlayCooldown), cooldownUntil });
        }

        GameError error = result.Error;
        return error switch
        {
            GameError.None => ResponseFor(result.Ticket),
            GameError.InvalidRequestId => BadRequest(new { code = error.ToString() }),
            GameError.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { code = error.ToString() }),
            GameError.RevisionConflict or GameError.QuickPlayJoinExpired => Conflict(new { code = error.ToString() }),
            _ => throw new InvalidOperationException("Unexpected quick play operation result.")
        };
    }

    [HttpPost("{ticketId:guid}/heartbeat")]
    public async Task<ActionResult<QuickPlayResponse>> Renew(Guid ticketId, CancellationToken cancellationToken) =>
        ResponseFor(await quickPlay.RenewAsync(PlayerId(), ticketId, cancellationToken));

    [HttpPost("{ticketId:guid}/cancel")]
    public async Task<ActionResult<QuickPlayResponse>> Cancel(Guid ticketId, [FromQuery] Guid? observedOfferId,
        CancellationToken cancellationToken) =>
        ResponseFor(await quickPlay.CancelAsync(PlayerId(), ticketId, observedOfferId, cancellationToken));

    [HttpPost("offers/{offerId:guid}/accept")]
    public Task<ActionResult<QuickPlayResponse>> Accept(Guid offerId, CancellationToken cancellationToken) =>
        RespondAsync(offerId, accept: true, cancellationToken);

    [HttpPost("offers/{offerId:guid}/decline")]
    public Task<ActionResult<QuickPlayResponse>> Decline(Guid offerId, CancellationToken cancellationToken) =>
        RespondAsync(offerId, accept: false, cancellationToken);

    private async Task<ActionResult<QuickPlayResponse>> RespondAsync(Guid offerId, bool accept, CancellationToken cancellationToken)
    {
        (QuickPlayTicket? ticket, Game? game) = await quickPlay.RespondAsync(PlayerId(), offerId, accept, cancellationToken);
        if (game is not null)
        {
            await notifications.NotifyAsync(game);
        }
        return ResponseFor(ticket);
    }

    private Guid PlayerId() => Guid.Parse(User.FindFirst("sub")!.Value);

    private void SetTimingHeaders(DateTimeOffset now, DateTimeOffset? cooldownUntil)
    {
        Response.Headers[ServerTimeHeader] = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        if (cooldownUntil is { } deadline && deadline > now)
        {
            Response.Headers[CooldownHeader] = deadline.ToString("O", CultureInfo.InvariantCulture);
        }
    }

    private ActionResult<QuickPlayResponse> ResponseFor(QuickPlayTicket? ticket)
    {
        if (ticket is null)
        {
            return NotFound(new { code = "NotFound" });
        }

        DateTimeOffset now = clock.GetUtcNow();
        return new QuickPlayResponse(ticket.Id, ticket.StatusAt(now).ToString(), ticket.EnqueuedAt,
            ticket.ExpiresAt, ticket.GameId, ticket.Offer is { } offer && (offer.ClosedAt is null || offer.ClosedAt > QuickPlayRetention.Cutoff(now))
                ? new QuickPlayOfferResponse(offer.Id, offer.Deadline, offer.Status.ToString(),
                    offer.ResponseFor(ticket.PlayerId)?.ToString(), now)
                : null, ticket.ObservedOfferId);
    }
}

public sealed record JoinQuickPlayRequest(Guid RequestId, Guid? PreviousTicketId = null);

public sealed record QuickPlayResponse(Guid Id, string Status, DateTimeOffset EnqueuedAt, DateTimeOffset ExpiresAt,
    Guid? GameId, QuickPlayOfferResponse? Offer, Guid? ObservedOfferId = null);

public sealed record QuickPlayOfferResponse(Guid Id, DateTimeOffset Deadline, string Status, string? YourResponse,
    DateTimeOffset ServerTime);
