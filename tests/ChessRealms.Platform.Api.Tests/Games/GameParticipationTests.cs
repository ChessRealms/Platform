using System.Net;
using System.Net.Http.Json;

using ChessRealms.Platform.Api.Controllers;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class GameParticipationTests : GameApiTestBase
{
    [Fact]
    public async Task DirectAcceptanceClosesBothSearchesAndPreventsPairing()
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        (_, string firstOtherToken) = await RegisterAndSignInAsync("first-other");
        (_, string secondOtherToken) = await RegisterAndSignInAsync("second-other");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        using HttpClient firstOther = CreateClient(firstOtherToken);
        using HttpClient secondOther = CreateClient(secondOtherToken);
        GameResponse invitation = await CreateGameAsync(sender, recipientId);
        QuickPlayResponse senderSearch = await JoinQuickPlayAsync(sender, NewQuickPlayRequestId());
        QuickPlayResponse firstOffer = await JoinQuickPlayAsync(firstOther, NewQuickPlayRequestId());
        QuickPlayResponse recipientSearch = await JoinQuickPlayAsync(recipient, NewQuickPlayRequestId());
        QuickPlayResponse secondOffer = await JoinQuickPlayAsync(secondOther, NewQuickPlayRequestId());
        await RespondToQuickPlayAsync(firstOther, firstOffer.Offer!.Id, "decline");
        await RespondToQuickPlayAsync(secondOther, secondOffer.Offer!.Id, "decline");
        Assert.Equal("Waiting", (await ReadQuickPlayAsync(sender)).Status);
        Assert.Equal("Waiting", (await ReadQuickPlayAsync(recipient)).Status);

        string url = $"/api/games/{invitation.Id}";
        GameResponse active = await AcceptGameAsync(recipient, url);
        Assert.Equal(invitation.Id, active.Id);
        Assert.Equal("Active", active.Status);
        Assert.Equal((senderSearch.Id, "Cancelled"), SearchState(await ReadQuickPlayAsync(sender)));
        Assert.Equal((recipientSearch.Id, "Cancelled"), SearchState(await ReadQuickPlayAsync(recipient)));
        Assert.Equal(active, await AcceptGameAsync(recipient, url));

        QuickPlayResponse available = await JoinQuickPlayAsync(firstOther, NewQuickPlayRequestId(), firstOffer.Id);
        Assert.Equal("Waiting", available.Status);
        Assert.Null(available.Offer);
        foreach ((HttpClient player, Guid previous) in new[] { (sender, senderSearch.Id), (recipient, recipientSearch.Id) })
        {
            using HttpResponseMessage trying = await player.PostAsJsonAsync("/api/quick-play",
                new JoinQuickPlayRequest(NewQuickPlayRequestId(), previous), Cancellation);
            Assert.Equal(HttpStatusCode.Conflict, trying.StatusCode);
            AlreadyPlaying denied = Assert.IsType<AlreadyPlaying>(await trying.Content.ReadFromJsonAsync<AlreadyPlaying>(Cancellation));
            Assert.Equal(("AlreadyPlaying", invitation.Id), (denied.Code, denied.GameId));
            Assert.Equal(invitation.Id, Assert.Single((await ListGamesAsync(player, "?status=Active")).Items).Id);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservationWinsOverAnInvitationAndExpiryRestoresOnlyTheAcceptedSearch(bool senderReserved)
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        (_, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        using HttpClient other = CreateClient(otherToken);
        GameResponse invitation = await CreateGameAsync(sender, recipientId);
        HttpClient reserved = senderReserved ? sender : recipient;
        QuickPlayResponse search = await JoinQuickPlayAsync(reserved, NewQuickPlayRequestId());
        QuickPlayResponse offer = await JoinQuickPlayAsync(other, NewQuickPlayRequestId());
        Guid offerId = Assert.IsType<QuickPlayOfferResponse>(offer.Offer).Id;
        QuickPlayResponse accepted = await RespondToQuickPlayAsync(reserved, offerId);

        string url = $"/api/games/{invitation.Id}";
        using HttpResponseMessage denied = await SendActionAsync(recipient, url, "accept", invitation.Revision);
        await AssertErrorAsync(denied, HttpStatusCode.Conflict, "PlayerReserved");
        Assert.Equal(invitation, (await ReadBoardAsync(recipient, url)).Game);
        Assert.Equal(offer, await ReadQuickPlayAsync(other));
        Assert.Equal(accepted, await ReadQuickPlayAsync(reserved));
        Assert.Empty((await ListGamesAsync(recipient, "?status=Active")).Items);

        Clock.Advance(TimeSpan.FromSeconds(20));
        GameResponse active = await AcceptGameAsync(recipient, url);
        Assert.Equal(invitation.Id, active.Id);
        Assert.Equal((search.Id, "Cancelled"), SearchState(await ReadQuickPlayAsync(reserved)));
        QuickPlayResponse missed = await ReadQuickPlayAsync(other);
        Assert.Equal("Expired", missed.Status);
        Assert.Equal("Missed", missed.Offer?.YourResponse);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidInvitationLeavesSearchAndPriorityIntact(bool expired)
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        GameResponse invitation = await CreateGameAsync(sender, recipientId);
        string url = $"/api/games/{invitation.Id}";
        long revision = invitation.Revision;
        if (expired)
        {
            Clock.Advance(TimeSpan.FromMinutes(5));
        }
        else
        {
            revision = (await ApplyActionAsync(sender, url, "cancel", revision)).Revision;
        }

        QuickPlayResponse waiting = await JoinQuickPlayAsync(sender, NewQuickPlayRequestId());
        using HttpResponseMessage failed = await SendActionAsync(recipient, url, "accept", revision);
        await AssertErrorAsync(failed, expired ? HttpStatusCode.Gone : HttpStatusCode.Conflict,
            expired ? "InvitationExpired" : "GameNotPending");
        Assert.Equal(waiting, await ReadQuickPlayAsync(sender));
    }

    [Fact]
    public async Task TwoConcurrentInvitationAcceptancesCanOnlyStartOneGameForTheSamePlayer()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        using HttpClient recipient = CreateClient(recipientToken);
        GameResponse firstInvitation = await CreateGameAsync(first, recipientId);
        GameResponse secondInvitation = await CreateGameAsync(second, recipientId);
        Task<HttpResponseMessage> firstAccept = SendActionAsync(recipient, $"/api/games/{firstInvitation.Id}", "accept", 0);
        Task<HttpResponseMessage> secondAccept = SendActionAsync(recipient, $"/api/games/{secondInvitation.Id}", "accept", 0);
        using HttpResponseMessage firstResult = await firstAccept;
        using HttpResponseMessage secondResult = await secondAccept;
        HttpResponseMessage[] results = [firstResult, secondResult];
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        await AssertErrorAsync(Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "PlayerAlreadyPlaying");
        Assert.Single((await ListGamesAsync(recipient, "?status=Active")).Items);
        Assert.Single((await ListGamesAsync(recipient)).Items);
    }

    [Fact]
    public async Task ConcurrentPairingAndInvitationAcceptanceHaveOneOutcome()
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        (_, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        using HttpClient other = CreateClient(otherToken);
        GameResponse invitation = await CreateGameAsync(sender, recipientId);
        QuickPlayResponse waiting = await JoinQuickPlayAsync(sender, NewQuickPlayRequestId());

        Task<HttpResponseMessage> accept = SendActionAsync(recipient, $"/api/games/{invitation.Id}", "accept", 0);
        Task<QuickPlayResponse> join = JoinQuickPlayAsync(other, NewQuickPlayRequestId());
        using HttpResponseMessage result = await accept;
        QuickPlayResponse otherTicket = await join;
        QuickPlayResponse current = await ReadQuickPlayAsync(sender);
        Assert.Equal(waiting.Id, current.Id);
        if (result.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal("Cancelled", current.Status);
            Assert.Equal("Waiting", otherTicket.Status);
            Assert.Equal(invitation.Id, Assert.Single((await ListGamesAsync(sender, "?status=Active")).Items).Id);
        }
        else
        {
            await AssertErrorAsync(result, HttpStatusCode.Conflict, "PlayerReserved");
            Assert.Equal("Offered", current.Status);
            Assert.Equal(Assert.IsType<QuickPlayOfferResponse>(otherTicket.Offer).Id, current.Offer?.Id);
            Assert.Empty((await ListGamesAsync(sender, "?status=Active")).Items);
            Assert.Equal(invitation.Id, Assert.Single((await ListGamesAsync(recipient)).Items).Id);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrivateLobbyWaitsForBothSeatsToLeaveQuickPlay(bool hostSearching)
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (_, string joinerToken) = await RegisterAndSignInAsync("joiner");
        (_, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient joiner = CreateClient(joinerToken);
        using HttpClient other = CreateClient(otherToken);
        LobbyResponse lobby = await CreateLobbyAsync(host);
        string url = $"/api/lobbies/{lobby.Id}";
        HttpClient searching = hostSearching ? host : joiner;
        await JoinQuickPlayAsync(searching, NewQuickPlayRequestId());
        using HttpResponseMessage busy = await SendActionAsync(joiner, url, "join", lobby.Revision);
        await AssertErrorAsync(busy, HttpStatusCode.Conflict, "PlayerSearching");

        QuickPlayResponse offer = await JoinQuickPlayAsync(other, NewQuickPlayRequestId());
        using HttpResponseMessage reserved = await SendActionAsync(joiner, url, "join", lobby.Revision);
        await AssertErrorAsync(reserved, HttpStatusCode.Conflict, "PlayerReserved");
        Assert.Equal(lobby with { IsOwner = false }, await joiner.GetFromJsonAsync<LobbyResponse>(url, Cancellation));

        await RespondToQuickPlayAsync(searching, offer.Offer!.Id, "decline");
        using HttpResponseMessage joined = await SendActionAsync(joiner, url, "join", lobby.Revision);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        LobbyResponse started = Assert.IsType<LobbyResponse>(await joined.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.NotNull(started.GameId);
        using HttpResponseMessage replay = await SendActionAsync(joiner, url, "join", lobby.Revision);
        Assert.Equal(started, await replay.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RematchWaitsForBothSeatsToLeaveQuickPlay(bool offererSearching)
    {
        (_, string offererToken) = await RegisterAndSignInAsync("offerer");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        (_, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient offerer = CreateClient(offererToken);
        using HttpClient recipient = CreateClient(recipientToken);
        using HttpClient other = CreateClient(otherToken);
        GameResponse invitation = await CreateGameAsync(offerer, recipientId);
        string url = $"/api/games/{invitation.Id}";
        GameResponse active = await AcceptGameAsync(recipient, url);
        GameResponse finished = await ApplyActionAsync(offerer, url, "resign", active.Revision);
        GameResponse offered = await ApplyActionAsync(offerer, url, "rematch/offer", finished.Revision);
        HttpClient searching = offererSearching ? offerer : recipient;
        await JoinQuickPlayAsync(searching, NewQuickPlayRequestId());
        using HttpResponseMessage busy = await SendActionAsync(recipient, url, "rematch/accept", offered.Revision);
        await AssertErrorAsync(busy, HttpStatusCode.Conflict, "PlayerSearching");

        QuickPlayResponse offer = await JoinQuickPlayAsync(other, NewQuickPlayRequestId());
        using HttpResponseMessage reserved = await SendActionAsync(recipient, url, "rematch/accept", offered.Revision);
        await AssertErrorAsync(reserved, HttpStatusCode.Conflict, "PlayerReserved");
        Assert.Equal(offered, (await ReadBoardAsync(recipient, url)).Game);
        await RespondToQuickPlayAsync(searching, offer.Offer!.Id, "decline");
        GameResponse started = await ApplyActionAsync(recipient, url, "rematch/accept", offered.Revision);
        Assert.NotNull(started.RematchGameId);
        using HttpResponseMessage replay = await SendActionAsync(recipient, url, "rematch/accept", offered.Revision);
        Assert.Equal(started, await replay.Content.ReadFromJsonAsync<GameResponse>(Cancellation));
    }

    private static (Guid Id, string Status) SearchState(QuickPlayResponse response) => (response.Id, response.Status);

    private sealed record AlreadyPlaying(string Code, Guid GameId);
}
