using System.Net;
using System.Net.Http.Json;

using ChessRealms.Platform.Api.Controllers;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class QuickPlayTests : GameApiTestBase
{
    [Fact]
    public async Task FirstDeliveryMustBeFreshAndLegacyIdsOnlyRecoverExistingTickets()
    {
        (Guid playerId, string token) = await RegisterAndSignInAsync("player");
        using HttpClient player = CreateClient(token);
        Guid unseen = NewQuickPlayRequestId();
        Clock.Advance(TimeSpan.FromMinutes(2));
        await AssertJoinExpiredAsync(player, unseen);
        await AssertJoinExpiredAsync(player, Guid.CreateVersion7(Clock.GetUtcNow().AddSeconds(31)));

        Guid legacy = Guid.NewGuid();
        await AssertJoinExpiredAsync(player, legacy);
        using HttpResponseMessage empty = await player.GetAsync("/api/quick-play", Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        Assert.Equal(Clock.GetUtcNow().ToUnixTimeMilliseconds(), long.Parse(Assert.Single(empty.Headers.GetValues("X-Quick-Play-Server-Time")),
            System.Globalization.CultureInfo.InvariantCulture));

        await using (AsyncServiceScope scope = CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            database.QuickPlayTickets.Add(new QuickPlayTicket(playerId, legacy, Clock.GetUtcNow()));
            await database.SaveChangesAsync(Cancellation);
        }

        Assert.Equal("Waiting", (await JoinQuickPlayAsync(player, legacy)).Status);
        await ChangeQuickPlayAsync(player, legacy, "cancel");
        Clock.Advance(TimeSpan.FromMinutes(10));
        await RunCleanupAsync();
        await AssertJoinExpiredAsync(player, legacy);
        Assert.Equal("Waiting", (await JoinQuickPlayAsync(player, NewQuickPlayRequestId())).Status);
    }

    [Fact]
    public async Task MatchedTicketsRecoverTheGameUntilTheBoundaryAndCleanupPreservesIt()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        Guid firstRequest = NewQuickPlayRequestId();
        await JoinQuickPlayAsync(first, firstRequest);
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>((await JoinQuickPlayAsync(second, NewQuickPlayRequestId())).Offer).Id;
        await RespondToQuickPlayAsync(first, offerId);
        Guid gameId = Assert.IsType<Guid>((await RespondToQuickPlayAsync(second, offerId)).GameId);

        Clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
        await RunCleanupAsync();
        Assert.Equal(gameId, (await RespondToQuickPlayAsync(first, offerId)).GameId);
        Assert.Equal(gameId, (await JoinQuickPlayAsync(first, firstRequest)).GameId);

        Clock.Advance(TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage expired = await first.PostAsync($"/api/quick-play/offers/{offerId}/accept", null, Cancellation);
        await AssertErrorAsync(expired, HttpStatusCode.NotFound, "NotFound");
        using HttpResponseMessage ticket = await first.GetAsync($"/api/quick-play/{firstRequest}", Cancellation);
        await AssertErrorAsync(ticket, HttpStatusCode.NotFound, "NotFound");
        await AssertJoinExpiredAsync(first, firstRequest);

        await RunCleanupAsync();
        await RunCleanupAsync();
        await using AsyncServiceScope scope = CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.False(await database.QuickPlayTickets.AnyAsync(Cancellation));
        Assert.False(await database.QuickPlayOffers.AnyAsync(Cancellation));
        Assert.True(await database.Games.AnyAsync(game => game.Id == gameId, Cancellation));
        await AssertJoinExpiredAsync(first, firstRequest);
    }

    [Fact]
    public async Task CleanupCanRaceWithANewSearchAndDoesNotRestartTheOriginalJoin()
    {
        (_, string token) = await RegisterAndSignInAsync("player");
        using HttpClient player = CreateClient(token);
        Guid old = NewQuickPlayRequestId();
        await JoinQuickPlayAsync(player, old);
        Clock.Advance(TimeSpan.FromSeconds(45) + TimeSpan.FromMinutes(10));

        Guid fresh = NewQuickPlayRequestId();
        Task<QuickPlayResponse> search = JoinQuickPlayAsync(player, fresh);
        await Task.WhenAll(search, RunCleanupAsync());
        Assert.Equal(fresh, (await search).Id);
        await AssertJoinExpiredAsync(player, old);
        Assert.Equal(fresh, (await ReadQuickPlayAsync(player)).Id);
        await using AsyncServiceScope scope = CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.Equal(fresh, (await database.QuickPlayTickets.SingleAsync(Cancellation)).Id);
    }

    [Fact]
    public async Task CleanupDropsAResolvedOfferAndKeepsTheRestoredSearchAndItsCancellationGuard()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        QuickPlayResponse initial = await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>((await JoinQuickPlayAsync(second, NewQuickPlayRequestId())).Offer).Id;
        await RespondToQuickPlayAsync(second, offerId, "decline");
        for (int index = 0; index < 20; index++)
        {
            Clock.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal("Waiting", (await ChangeQuickPlayAsync(first, initial.Id, "heartbeat")).Status);
        }

        await RunCleanupAsync();
        QuickPlayResponse restored = await ReadQuickPlayAsync(first);
        Assert.Equal(initial.EnqueuedAt, restored.EnqueuedAt);
        Assert.Equal(offerId, restored.ObservedOfferId);
        Assert.Null(restored.Offer);
        Assert.Equal("Waiting", (await ChangeQuickPlayAsync(first, initial.Id, "cancel")).Status);
        Assert.Equal("Cancelled", (await ChangeQuickPlayAsync(first, initial.Id, $"cancel?observedOfferId={offerId}")).Status);
    }

    [Fact]
    public async Task FourConcurrentSearchesAndConfirmationsCreateTwoDistinctBlitzGames()
    {
        var registered = new List<(Guid Id, string Token)>();
        for (int index = 0; index < 4; index++)
        {
            registered.Add(await RegisterAndSignInAsync($"player{index}"));
        }
        using HttpClient first = CreateClient(registered[0].Token);
        using HttpClient second = CreateClient(registered[1].Token);
        using HttpClient third = CreateClient(registered[2].Token);
        using HttpClient fourth = CreateClient(registered[3].Token);
        HttpClient[] clients = [first, second, third, fourth];
        Guid[] requests = clients.Select(_ => NewQuickPlayRequestId()).ToArray();

        await Task.WhenAll(clients.Select((client, index) => JoinQuickPlayAsync(client, requests[index])));
        QuickPlayResponse[] tickets = await Task.WhenAll(clients.Select((client, index) =>
            ReadQuickPlayAsync(client, $"/api/quick-play/{requests[index]}")));
        Assert.All(tickets, ticket =>
        {
            Assert.Equal("Offered", ticket.Status);
            Assert.Null(ticket.GameId);
            Assert.Equal(Clock.GetUtcNow().AddSeconds(20), ticket.Offer?.Deadline);
        });
        Assert.Equal(2, tickets.Select(ticket => ticket.Offer!.Id).Distinct().Count());
        Assert.Empty((await ListGamesAsync(first, "?status=Active")).Items);
        Clock.Advance(TimeSpan.FromSeconds(10));
        await Task.WhenAll(clients.Select((client, index) => RespondToQuickPlayAsync(client, tickets[index].Offer!.Id)));
        tickets = await Task.WhenAll(clients.Select(client => ReadQuickPlayAsync(client)));
        Assert.All(tickets, ticket => Assert.Equal("Matched", ticket.Status));
        Assert.Equal(2, tickets.Select(ticket => ticket.GameId).Distinct().Count());

        foreach (var pair in tickets.Select((ticket, index) => (ticket, index)).GroupBy(item => item.ticket.GameId))
        {
            var matched = pair.ToArray();
            Assert.Equal(2, matched.Length);
            string url = $"/api/games/{pair.Key}";
            GameResponse game = (await ReadBoardAsync(clients[matched[0].index], url)).Game;
            Assert.Equal(game, (await ReadBoardAsync(clients[matched[1].index], url)).Game);
            Assert.Equal("Active", game.Status);
            Assert.Equal(0, game.Revision);
            Assert.Equal("Blitz5", game.Clock?.TimeControl);
            Assert.Equal(Clock.GetUtcNow().AddMinutes(5), game.Clock?.TurnDeadline);
            Assert.Equal(matched.Select(item => registered[item.index].Id).Order(), new[] { game.WhitePlayerId, game.BlackPlayerId }.Order());
        }
    }

    [Fact]
    public async Task QuickPlayRecoversMatchesAcrossTabsAndKeepsThemOutOfTheInvitationLimit()
    {
        (Guid firstId, string firstToken) = await RegisterAndSignInAsync("first");
        (Guid secondId, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        using HttpClient anonymous = CreateClient();
        using HttpResponseMessage rejected = await anonymous.PostAsJsonAsync("/api/quick-play",
            new JoinQuickPlayRequest(NewQuickPlayRequestId()), Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        Guid key = NewQuickPlayRequestId();
        Guid otherTab = NewQuickPlayRequestId();
        QuickPlayResponse waiting = await JoinQuickPlayAsync(first, key);
        Assert.Equal("Waiting", waiting.Status);
        Assert.Equal(waiting, await JoinQuickPlayAsync(first, otherTab));
        using HttpResponseMessage hidden = await second.GetAsync($"/api/quick-play/{key}", Cancellation);
        await AssertErrorAsync(hidden, HttpStatusCode.NotFound, "NotFound");
        using HttpResponseMessage hiddenCancel = await SendActionAsync(second, $"/api/quick-play/{key}", "cancel", 0);
        await AssertErrorAsync(hiddenCancel, HttpStatusCode.NotFound, "NotFound");

        Guid secondKey = NewQuickPlayRequestId();
        QuickPlayResponse opponent = await JoinQuickPlayAsync(second, secondKey);
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>(opponent.Offer).Id;
        Assert.Equal("Offered", opponent.Status);
        Assert.Null(opponent.GameId);
        QuickPlayResponse offered = await ReadQuickPlayAsync(first);
        Assert.Equal(offerId, offered.Offer?.Id);
        Assert.Equal(offered, await ChangeQuickPlayAsync(first, key, "cancel"));
        Assert.Equal(offered, await ChangeQuickPlayAsync(first, key, "heartbeat"));
        Assert.Equal(offered, await JoinQuickPlayAsync(first, otherTab));
        using HttpResponseMessage anonymousAccept = await anonymous.PostAsync($"/api/quick-play/offers/{offerId}/accept", null, Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousAccept.StatusCode);
        (_, string outsiderToken) = await RegisterAndSignInAsync("outsider");
        using HttpClient outsider = CreateClient(outsiderToken);
        using HttpResponseMessage outsiderAccept = await outsider.PostAsync($"/api/quick-play/offers/{offerId}/accept", null, Cancellation);
        await AssertErrorAsync(outsiderAccept, HttpStatusCode.NotFound, "NotFound");

        QuickPlayResponse accepted = await RespondToQuickPlayAsync(first, offerId);
        Assert.Equal("Accepted", accepted.Offer?.YourResponse);
        Assert.Equal(accepted, await ReadQuickPlayAsync(first));
        Assert.Equal(accepted, await RespondToQuickPlayAsync(first, offerId, "decline"));
        Assert.Null(accepted.GameId);
        Assert.Empty((await ListGamesAsync(first, "?status=Active")).Items);

        QuickPlayResponse started = await RespondToQuickPlayAsync(second, offerId);
        QuickPlayResponse matched = await ReadQuickPlayAsync(first);
        Assert.Equal("Matched", matched.Status);
        Assert.Equal(Assert.IsType<Guid>(started.GameId), matched.GameId);
        Assert.Equal(started, await RespondToQuickPlayAsync(second, offerId));
        Assert.Equal(matched, await RespondToQuickPlayAsync(first, offerId));
        Assert.Equal(matched, await JoinQuickPlayAsync(first, key));
        Assert.Equal(matched, await JoinQuickPlayAsync(first, otherTab));
        Assert.Equal(matched, await JoinQuickPlayAsync(first, NewQuickPlayRequestId(), previous: key));
        Assert.Equal(started, await JoinQuickPlayAsync(second, secondKey));
        Assert.Equal(matched, await ChangeQuickPlayAsync(first, key, "cancel"));
        Assert.Single((await ListGamesAsync(first, "?status=Active")).Items);

        GameResponse game = (await ReadBoardAsync(first, $"/api/games/{matched.GameId}")).Game;
        HttpClient creator = game.WhitePlayerId == firstId ? first : second;
        Guid invitee = game.WhitePlayerId == firstId ? secondId : firstId;
        for (int index = 0; index < 5; index++)
        {
            GameResponse invite = await CreateGameAsync(creator, invitee);
            await ApplyActionAsync(creator, $"/api/games/{invite.Id}", "cancel", invite.Revision);
        }
        using HttpResponseMessage limited = await creator.PostAsJsonAsync("/api/games", new CreateGameRequest(invitee), Cancellation);
        await AssertErrorAsync(limited, HttpStatusCode.TooManyRequests, "InvitationRateLimited");
    }

    [Fact]
    public async Task OnlyHeartbeatsExtendQuickPlayAndAnExpiredRequestNeverRejoins()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        Guid key = NewQuickPlayRequestId();
        QuickPlayResponse waiting = await JoinQuickPlayAsync(first, key);
        Assert.Equal(Clock.GetUtcNow().AddSeconds(45), waiting.ExpiresAt);
        Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(waiting, await ReadQuickPlayAsync(first));
        Assert.Equal(waiting, await JoinQuickPlayAsync(first, key));

        QuickPlayResponse renewed = await ChangeQuickPlayAsync(first, key, "heartbeat");
        Assert.Equal(Clock.GetUtcNow().AddSeconds(45), renewed.ExpiresAt);
        Assert.Equal(waiting.EnqueuedAt, renewed.EnqueuedAt);
        Clock.Advance(TimeSpan.FromSeconds(45));
        Assert.Equal("Expired", (await ReadQuickPlayAsync(first)).Status);
        Assert.Equal("Expired", (await ChangeQuickPlayAsync(first, key, "heartbeat")).Status);

        QuickPlayResponse outsider = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        Assert.Equal("Waiting", outsider.Status);
        Assert.Equal("Expired", (await JoinQuickPlayAsync(first, key)).Status);
        QuickPlayResponse offered = await JoinQuickPlayAsync(first, NewQuickPlayRequestId(), previous: key);
        Assert.Equal("Offered", offered.Status);
        Assert.Equal(offered.Offer?.Id, (await ReadQuickPlayAsync(second)).Offer?.Id);
        Assert.Empty(await ReadCooldownOutcomesAsync());
    }

    [Fact]
    public async Task ConcurrentQuickPlayCancellationAndMatchingHaveOneOutcome()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        Guid key = NewQuickPlayRequestId();
        await JoinQuickPlayAsync(first, key);

        QuickPlayResponse[] results = await Task.WhenAll(
            ChangeQuickPlayAsync(first, key, "cancel"), JoinQuickPlayAsync(second, NewQuickPlayRequestId()));
        if (results[0].Status == "Cancelled")
        {
            Assert.Equal("Waiting", results[1].Status);
            Assert.Null(results[1].GameId);
            Assert.Empty((await ListGamesAsync(first, "?status=Active")).Items);
        }
        else
        {
            Assert.Equal("Offered", results[0].Status);
            Assert.Equal("Offered", results[1].Status);
            Assert.Equal(Assert.IsType<QuickPlayOfferResponse>(results[0].Offer), results[1].Offer);
        }
    }

    [Fact]
    public async Task CancellingBeforePairingLeavesTheOtherPlayerSearchingAndCannotCancelANewerTicket()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        QuickPlayResponse waiting = await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse cancelled = await ChangeQuickPlayAsync(first, waiting.Id, "cancel");
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Waiting", (await JoinQuickPlayAsync(second, NewQuickPlayRequestId())).Status);
        QuickPlayResponse offered = await JoinQuickPlayAsync(first, NewQuickPlayRequestId(), previous: waiting.Id);
        Assert.Equal("Offered", offered.Status);
        Assert.Equal(cancelled, await ChangeQuickPlayAsync(first, waiting.Id, "cancel"));
        Assert.Equal(offered, await ReadQuickPlayAsync(first));
    }

    [Theory]
    [InlineData(19_999)]
    [InlineData(20_000)]
    [InlineData(20_001)]
    public async Task OnlyAnOnTimeSecondAcceptanceStartsTheGame(int elapsedMilliseconds)
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (Guid secondId, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        QuickPlayResponse waiting = await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse offered = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        QuickPlayOfferResponse offer = Assert.IsType<QuickPlayOfferResponse>(offered.Offer);

        await RespondToQuickPlayAsync(first, offer.Id);
        Clock.Advance(TimeSpan.FromMilliseconds(elapsedMilliseconds));
        QuickPlayResponse result = await RespondToQuickPlayAsync(second, offer.Id);
        if (elapsedMilliseconds < 20_000)
        {
            Guid gameId = Assert.IsType<Guid>(result.GameId);
            GameResponse game = (await ReadBoardAsync(first, $"/api/games/{gameId}")).Game;
            Assert.Equal(Clock.GetUtcNow().AddMinutes(5), game.Clock?.TurnDeadline);
            Assert.Empty(await ReadCooldownOutcomesAsync());
        }
        else
        {
            Assert.Equal("Expired", result.Status);
            Assert.Equal("Missed", result.Offer?.YourResponse);
            Assert.Null(result.GameId);
            QuickPlayResponse resumed = await ReadQuickPlayAsync(first);
            Assert.Equal("Waiting", resumed.Status);
            Assert.Equal(waiting.Id, resumed.Id);
            Assert.Equal(waiting.EnqueuedAt, resumed.EnqueuedAt);
            Assert.Equal(offer.Deadline.AddSeconds(45), resumed.ExpiresAt);
            Assert.Equal("Accepted", resumed.Offer?.YourResponse);
            Assert.Empty((await ListGamesAsync(second, "?status=Active")).Items);
            Assert.Equal(resumed, await ChangeQuickPlayAsync(first, waiting.Id, "cancel"));
            Assert.Equal("Cancelled",
                (await ChangeQuickPlayAsync(first, waiting.Id, $"cancel?observedOfferId={offer.Id}")).Status);
            Assert.Equal(new CooldownOutcome(secondId, offer.Id, "Missed", offer.Deadline),
                Assert.Single(await ReadCooldownOutcomesAsync()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondDeclineOnlyLeavesTheSearchRestoredFromItsOffer(bool pairAgain)
    {
        (Guid firstId, string firstToken) = await RegisterAndSignInAsync("first");
        (Guid secondId, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        QuickPlayResponse initial = await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse offered = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>(offered.Offer).Id;
        Clock.Advance(TimeSpan.FromSeconds(3));
        DateTimeOffset firstDecline = Clock.GetUtcNow();
        Assert.Equal("Cancelled", (await RespondToQuickPlayAsync(second, offerId, "decline")).Status);
        QuickPlayResponse restored = await ReadQuickPlayAsync(first);
        Assert.Equal("Waiting", restored.Status);
        Assert.Equal(initial.EnqueuedAt, restored.EnqueuedAt);
        Assert.Equal(Clock.GetUtcNow().AddSeconds(45), restored.ExpiresAt);
        Clock.Advance(TimeSpan.FromSeconds(1));

        if (pairAgain)
        {
            QuickPlayResponse next = await JoinQuickPlayAsync(second, NewQuickPlayRequestId(), previous: offered.Id);
            QuickPlayResponse latest = await RespondToQuickPlayAsync(first, offerId, "decline");
            Assert.Equal("Offered", latest.Status);
            Assert.NotEqual(offerId, next.Offer?.Id);
            Assert.Equal(next.Offer?.Id, latest.Offer?.Id);
            Assert.Null(latest.Offer?.YourResponse);
        }
        else
        {
            QuickPlayResponse left = await RespondToQuickPlayAsync(first, offerId, "decline");
            Assert.Equal("Cancelled", left.Status);
            Assert.Equal("Declined", left.Offer?.YourResponse);
        }

        await RespondToQuickPlayAsync(second, offerId, "decline");
        await RespondToQuickPlayAsync(first, offerId, "decline");
        CooldownOutcome[] outcomes = await ReadCooldownOutcomesAsync();
        Assert.Equal(pairAgain ? 1 : 2, outcomes.Length);
        Assert.Contains(new CooldownOutcome(secondId, offerId, "Declined", firstDecline), outcomes);
        if (!pairAgain)
        {
            Assert.Contains(new CooldownOutcome(firstId, offerId, "Declined", Clock.GetUtcNow()), outcomes);
        }
    }

    [Fact]
    public async Task SimultaneousDeclinesRecordOneOutcomeForEachPlayer()
    {
        (Guid firstId, string firstToken) = await RegisterAndSignInAsync("first");
        (Guid secondId, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse offered = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>(offered.Offer).Id;

        await Task.WhenAll(RespondToQuickPlayAsync(first, offerId, "decline"), RespondToQuickPlayAsync(second, offerId, "decline"));
        CooldownOutcome[] outcomes = await ReadCooldownOutcomesAsync();
        Assert.Equal(2, outcomes.Length);
        Assert.Contains(new CooldownOutcome(firstId, offerId, "Declined", Clock.GetUtcNow()), outcomes);
        Assert.Contains(new CooldownOutcome(secondId, offerId, "Declined", Clock.GetUtcNow()), outcomes);
    }

    [Fact]
    public async Task ConcurrentCleanupAndReadsRecordBothMissesOnceAndEvictThemAtTenMinutes()
    {
        (Guid firstId, string firstToken) = await RegisterAndSignInAsync("first");
        (Guid secondId, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse offered = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        QuickPlayOfferResponse offer = Assert.IsType<QuickPlayOfferResponse>(offered.Offer);
        Clock.Advance(TimeSpan.FromSeconds(28));
        Task<QuickPlayResponse[]> reads = Task.WhenAll(ReadQuickPlayAsync(first), ReadQuickPlayAsync(second));
        await Task.WhenAll(reads, RunCleanupAsync(), RunCleanupAsync());
        foreach (QuickPlayResponse expired in await reads)
        {
            Assert.Equal("Expired", expired.Status);
            Assert.Equal("Missed", expired.Offer?.YourResponse);
            Assert.Equal(offer.Id, expired.Offer?.Id);
            Assert.Null(expired.GameId);
        }
        CooldownOutcome[] outcomes = await ReadCooldownOutcomesAsync();
        Assert.Equal(2, outcomes.Length);
        Assert.Contains(new CooldownOutcome(firstId, offer.Id, "Missed", offer.Deadline), outcomes);
        Assert.Contains(new CooldownOutcome(secondId, offer.Id, "Missed", offer.Deadline), outcomes);

        Clock.Advance(offer.Deadline.AddMinutes(10).AddMilliseconds(-1) - Clock.GetUtcNow());
        await RunCleanupAsync();
        Assert.Equal(2, (await ReadCooldownOutcomesAsync()).Length);
        Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Task.WhenAll(RunCleanupAsync(), RunCleanupAsync());
        Assert.Empty(await ReadCooldownOutcomesAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupDoesNotRecordMissesWithoutReliableEvidenceOrOutsideTheWindow(bool preDeploymentOffer)
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        if (preDeploymentOffer)
        {
            await using AsyncServiceScope scope = CreateScope();
            PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await database.Database.MigrateAsync("20261212065807_UnusedInvitationRetention", Cancellation);
            await database.Database.MigrateAsync(Cancellation);
        }

        Clock.Advance(TimeSpan.FromSeconds(preDeploymentOffer ? 20 : 620));
        await RunCleanupAsync();
        Assert.Empty(await ReadCooldownOutcomesAsync());
    }

    [Fact]
    public async Task HeartbeatPairsRestoredSearchesWithoutANewJoin()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        (_, string thirdToken) = await RegisterAndSignInAsync("third");
        (_, string fourthToken) = await RegisterAndSignInAsync("fourth");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        using HttpClient third = CreateClient(thirdToken);
        using HttpClient fourth = CreateClient(fourthToken);
        QuickPlayResponse firstTicket = await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        Guid firstOffer = Assert.IsType<QuickPlayOfferResponse>((await JoinQuickPlayAsync(second, NewQuickPlayRequestId())).Offer).Id;
        QuickPlayResponse thirdTicket = await JoinQuickPlayAsync(third, NewQuickPlayRequestId());
        Guid secondOffer = Assert.IsType<QuickPlayOfferResponse>((await JoinQuickPlayAsync(fourth, NewQuickPlayRequestId())).Offer).Id;
        await RespondToQuickPlayAsync(second, firstOffer, "decline");
        await RespondToQuickPlayAsync(fourth, secondOffer, "decline");

        QuickPlayResponse rematched = await ChangeQuickPlayAsync(first, firstTicket.Id, "heartbeat");
        QuickPlayResponse other = await ReadQuickPlayAsync(third);
        Assert.Equal("Offered", rematched.Status);
        Assert.Equal("Offered", other.Status);
        Assert.Equal(thirdTicket.Id, other.Id);
        Assert.Equal(firstTicket.EnqueuedAt, rematched.EnqueuedAt);
        Assert.Equal(thirdTicket.EnqueuedAt, other.EnqueuedAt);
        Assert.NotEqual(firstOffer, rematched.Offer?.Id);
        Assert.NotEqual(secondOffer, other.Offer?.Id);
        Assert.Equal(Assert.IsType<QuickPlayOfferResponse>(rematched.Offer), other.Offer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedGameCreationRollsBackTheSecondAcceptanceWithoutCountingAMiss(bool expireAfterFailure)
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        await JoinQuickPlayAsync(first, NewQuickPlayRequestId());
        QuickPlayResponse offered = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>(offered.Offer).Id;
        QuickPlayResponse accepted = await RespondToQuickPlayAsync(first, offerId);
        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await database.Database.ExecuteSqlRawAsync(
            """ALTER TABLE "Games" ADD CONSTRAINT "RejectTestGame" CHECK (false) NOT VALID""", Cancellation);

        using HttpResponseMessage failed = await second.PostAsync($"/api/quick-play/offers/{offerId}/accept", null, Cancellation);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(accepted, await ReadQuickPlayAsync(first));
        Assert.Equal(offered, await ReadQuickPlayAsync(second));
        Assert.Empty((await ListGamesAsync(second, "?status=Active")).Items);

        await database.Database.ExecuteSqlRawAsync(
            """
            ALTER TABLE "Games" DROP CONSTRAINT "RejectTestGame"
            """, Cancellation);
        if (expireAfterFailure)
        {
            await RestartApiAsync();
            using HttpClient restoredFirst = CreateClient(firstToken);
            using HttpClient restoredSecond = CreateClient(secondToken);
            Clock.Advance(TimeSpan.FromSeconds(20));
            await RunCleanupAsync();
            Assert.Equal("Waiting", (await ReadQuickPlayAsync(restoredFirst)).Status);
            QuickPlayResponse expired = await ReadQuickPlayAsync(restoredSecond);
            Assert.Equal("Expired", expired.Status);
            Assert.Null(expired.Offer?.YourResponse);
            Assert.Null(expired.GameId);
            Assert.Empty(await ReadCooldownOutcomesAsync());
            return;
        }

        QuickPlayResponse recovered = await RespondToQuickPlayAsync(second, offerId);
        Assert.Equal("Matched", recovered.Status);
        Assert.NotNull(recovered.GameId);
        Assert.Equal(recovered, await RespondToQuickPlayAsync(second, offerId));
        Assert.Empty(await ReadCooldownOutcomesAsync());
    }

    private sealed record CooldownOutcome(Guid PlayerId, Guid OfferId, string Kind, DateTimeOffset OccurredAt);

    private async Task<CooldownOutcome[]> ReadCooldownOutcomesAsync()
    {
        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        return await database.Database.SqlQueryRaw<CooldownOutcome>(
            """SELECT "PlayerId", "OfferId", "Kind", "OccurredAt" FROM "QuickPlayCooldownOutcomes" """).ToArrayAsync(Cancellation);
    }

    private async Task RunCleanupAsync()
    {
        await using AsyncServiceScope scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<QuickPlayCleanup>().RunBatchAsync(Cancellation);
    }

    private async Task AssertJoinExpiredAsync(HttpClient client, Guid requestId)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/quick-play",
            new JoinQuickPlayRequest(requestId), Cancellation);
        await AssertErrorAsync(response, HttpStatusCode.Conflict, "QuickPlayJoinExpired");
    }

    private async Task<QuickPlayResponse> ChangeQuickPlayAsync(HttpClient client, Guid id, string action)
    {
        using HttpResponseMessage response = await client.PostAsync($"/api/quick-play/{id}/{action}", null, Cancellation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<QuickPlayResponse>(await response.Content.ReadFromJsonAsync<QuickPlayResponse>(Cancellation));
    }
}
