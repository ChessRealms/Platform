using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;

using ChessRealms.Platform.Api.Controllers;
using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class GameLobbyTests : GameApiTestBase
{
    [Fact]
    public async Task SimultaneousLobbyJoinsCreateOneGameAndTheWinnerCanRetryAfterExpiry()
    {
        (Guid hostId, string hostToken) = await RegisterAndSignInAsync("host");
        (Guid guestId, string guestToken) = await RegisterAndSignInAsync("guest");
        (Guid otherId, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateClient(guestToken);
        using HttpClient other = CreateClient(otherToken);
        using HttpClient anonymous = CreateClient();
        LobbyResponse lobby = await CreateLobbyAsync(host);
        string url = $"/api/lobbies/{lobby.Id}";

        using HttpResponseMessage anonymousRead = await anonymous.GetAsync(url, Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);
        LobbyResponse preview = Assert.IsType<LobbyResponse>(await guest.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.Equal("host", preview.HostName);
        Assert.False(preview.IsOwner);
        Assert.Equal("Open", preview.Status);
        Assert.Null(preview.GameId);
        Assert.Empty((await ListGamesAsync(guest)).Items);
        Assert.Empty((await ListGamesAsync(host, "?status=Active")).Items);
        GameListItemResponse invitation = Assert.Single((await ListGamesAsync(host)).Items);
        Assert.Equal(lobby.Id, invitation.Id);
        Assert.True(invitation.IsLobby);
        Assert.Null(invitation.OpponentId);
        using HttpResponseMessage selfJoin = await host.PostAsJsonAsync($"{url}/join", new GameRevisionRequest(0), Cancellation);
        await AssertErrorAsync(selfJoin, HttpStatusCode.Forbidden, "Forbidden");
        using HttpResponseMessage guestCancel = await guest.PostAsJsonAsync($"{url}/cancel", new GameRevisionRequest(0), Cancellation);
        await AssertErrorAsync(guestCancel, HttpStatusCode.Forbidden, "Forbidden");

        GameRevisionRequest revision = new(lobby.Revision);
        Task<HttpResponseMessage> first = guest.PostAsJsonAsync($"{url}/join", revision, Cancellation);
        Task<HttpResponseMessage> second = other.PostAsJsonAsync($"{url}/join", revision, Cancellation);
        using HttpResponseMessage guestResponse = await first;
        using HttpResponseMessage otherResponse = await second;
        HttpResponseMessage[] responses = [guestResponse, otherResponse];
        HttpResponseMessage success = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        await AssertLobbyUnavailableAsync(Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NotFound));
        LobbyResponse joined = Assert.IsType<LobbyResponse>(await success.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal("Joined", joined.Status);
        Assert.Equal(1, joined.Revision);
        Guid gameId = Assert.IsType<Guid>(joined.GameId);
        HttpClient winner = success == guestResponse ? guest : other;
        HttpClient loser = success == guestResponse ? other : guest;

        Clock.Advance(TimeSpan.FromMinutes(5));
        using HttpResponseMessage retry = await winner.PostAsJsonAsync($"{url}/join", revision, Cancellation);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(joined with { ServerTime = Clock.GetUtcNow() }, await retry.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        LobbyResponse hostView = Assert.IsType<LobbyResponse>(await host.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.True(hostView.IsOwner);
        Assert.Equal(gameId, hostView.GameId);
        LobbyResponse joinerView = Assert.IsType<LobbyResponse>(await winner.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.False(joinerView.IsOwner);
        Assert.Equal(gameId, joinerView.GameId);
        using HttpResponseMessage loserRead = await loser.GetAsync(url, Cancellation);
        await AssertLobbyUnavailableAsync(loserRead);
        using HttpResponseMessage loserJoin = await SendActionAsync(loser, url, "join", lobby.Revision);
        await AssertLobbyUnavailableAsync(loserJoin);
        using HttpResponseMessage loserCancel = await SendActionAsync(loser, url, "cancel", lobby.Revision);
        await AssertLobbyUnavailableAsync(loserCancel);
        using HttpResponseMessage loserBoard = await loser.GetAsync($"/api/games/{gameId}/board", Cancellation);
        Assert.Equal(HttpStatusCode.NotFound, loserBoard.StatusCode);

        GameResponse active = (await ReadBoardAsync(winner, $"/api/games/{gameId}")).Game;
        Assert.Equal((hostId, success == guestResponse ? guestId : otherId), (active.WhitePlayerId, active.BlackPlayerId));
        Assert.Equal("Active", active.Status);
        Assert.Equal(0, active.Revision);
        Assert.Equal(gameId, Assert.Single((await ListGamesAsync(host, "?status=Active")).Items).Id);
        Assert.Empty((await ListGamesAsync(host)).Items);
        Assert.Empty((await ListGamesAsync(host, "?status=ClosedInvitations")).Items);
        string gameUrl = $"/api/games/{gameId}";
        GameResponse moved = await MakeMoveAsync(host, gameUrl, "e2e4", active.Revision);
        Assert.Equal(moved, (await ReadBoardAsync(winner, gameUrl)).Game);
        await ApplyActionAsync(winner, gameUrl, "resign", moved.Revision);
        foreach ((HttpClient player, string color) in new[] { (host, "White"), (winner, "Black") })
        {
            LobbyResponse reopened = Assert.IsType<LobbyResponse>(await player.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
            Assert.Equal(gameId, reopened.GameId);
            Assert.Equal(color, (await ReadReplayAsync(player, gameUrl)).ViewerColor);
        }
        using HttpResponseMessage loserReplay = await loser.GetAsync(gameUrl + "/replay", Cancellation);
        await AssertErrorAsync(loserReplay, HttpStatusCode.NotFound, "NotFound");
    }

    [Fact]
    public async Task JoiningAndCancellingTheSameLobbyCommitOnlyOneOutcome()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (_, string guestToken) = await RegisterAndSignInAsync("guest");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateClient(guestToken);
        LobbyResponse lobby = await CreateLobbyAsync(host);
        string url = $"/api/lobbies/{lobby.Id}";
        GameRevisionRequest revision = new(lobby.Revision);

        Task<HttpResponseMessage> join = guest.PostAsJsonAsync($"{url}/join", revision, Cancellation);
        Task<HttpResponseMessage> cancel = host.PostAsJsonAsync($"{url}/cancel", revision, Cancellation);
        using HttpResponseMessage joinResponse = await join;
        using HttpResponseMessage cancelResponse = await cancel;
        HttpResponseMessage[] responses = [joinResponse, cancelResponse];
        HttpResponseMessage success = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        await AssertErrorAsync(Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "RevisionConflict");
        LobbyResponse committed = Assert.IsType<LobbyResponse>(await success.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal(1, committed.Revision);
        Assert.Equal(success == joinResponse ? "Joined" : "Cancelled", committed.Status);
        Assert.Equal(committed with { IsOwner = true }, await host.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.Equal(committed with { IsOwner = false }, await guest.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.Equal(success == joinResponse ? 1 : 0, (await ListGamesAsync(host, "?status=Active")).Items.Count);
    }

    [Fact]
    public async Task LobbiesShareTheOutgoingQuotaAndExpireBeforeJoinOrCancel()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (Guid guestId, string guestToken) = await RegisterAndSignInAsync("guest");
        (Guid otherId, _) = await RegisterAndSignInAsync("other");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateClient(guestToken);
        GameResponse direct = await CreateGameAsync(host, guestId);
        CreateLobbyRequest request = new(NewInvitationRequestId());
        LobbyResponse first = await CreateLobbyAsync(host, request);
        Assert.Equal(Clock.GetUtcNow().AddMinutes(5), first.ExpiresAt);
        Assert.Equal(Clock.GetUtcNow(), first.ServerTime);

        Task<HttpResponseMessage> nextLink = host.PostAsJsonAsync("/api/lobbies", new CreateLobbyRequest(NewInvitationRequestId()), Cancellation);
        Task<HttpResponseMessage> nextDirect = host.PostAsJsonAsync("/api/games", new CreateGameRequest(otherId), Cancellation);
        using HttpResponseMessage next = await nextLink;
        using HttpResponseMessage another = await nextDirect;
        HttpResponseMessage[] responses = [next, another];
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        await AssertErrorAsync(Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "InvitationLimitReached");
        GameListResponse invitations = await ListGamesAsync(host);
        Assert.Equal(3, invitations.Items.Count);
        Assert.Contains(invitations.Items, item => !item.IsLobby && item.Id == direct.Id);
        using HttpResponseMessage replay = await host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(first, await replay.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));

        Clock.Advance(TimeSpan.FromMinutes(5));
        string url = $"/api/lobbies/{first.Id}";
        using HttpResponseMessage join = await guest.PostAsJsonAsync($"{url}/join", new GameRevisionRequest(0), Cancellation);
        await AssertErrorAsync(join, HttpStatusCode.Gone, "InvitationExpired");
        using HttpResponseMessage cancel = await host.PostAsJsonAsync($"{url}/cancel", new GameRevisionRequest(0), Cancellation);
        await AssertErrorAsync(cancel, HttpStatusCode.Gone, "InvitationExpired");
        LobbyResponse expired = Assert.IsType<LobbyResponse>(await guest.GetFromJsonAsync<LobbyResponse>(url, Cancellation));
        Assert.Equal("Expired", expired.Status);
        Assert.Equal(first.ExpiresAt, expired.ServerTime);
        Assert.Null(expired.GameId);
        Assert.Empty((await ListGamesAsync(host)).Items);
        Assert.Equal(3, (await ListGamesAsync(host, "?status=ClosedInvitations")).Items.Count);
        await CreateLobbyAsync(host);
    }

    [Fact]
    public async Task ConcurrentLobbyCreationUsesOneSlotAndItsReplayExpiresAtTenMinutes()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (Guid guestId, _) = await RegisterAndSignInAsync("guest");
        using HttpClient host = CreateClient(hostToken);
        await CreateGameAsync(host, guestId);
        await CreateLobbyAsync(host);
        CreateLobbyRequest request = new(Guid.CreateVersion7(Clock.GetUtcNow().AddMinutes(-1)), "Blitz5");

        Task<HttpResponseMessage> first = host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        Task<HttpResponseMessage> second = host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        using HttpResponseMessage firstResponse = await first;
        using HttpResponseMessage secondResponse = await second;
        HttpResponseMessage[] responses = [firstResponse, secondResponse];
        HttpResponseMessage created = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        HttpResponseMessage replayed = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        LobbyResponse original = Assert.IsType<LobbyResponse>(await created.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal(original, await replayed.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal(3, (await ListGamesAsync(host)).Items.Count);

        Clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage before = await host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        LobbyResponse recovered = Assert.IsType<LobbyResponse>(await before.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal((original.Id, "Expired", original.ExpiresAt), (recovered.Id, recovered.Status, recovered.ExpiresAt));

        Clock.Advance(TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage expired = await host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        await AssertErrorAsync(expired, HttpStatusCode.Conflict, "InvitationCreationExpired");

        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.Equal(1, await database.PrivateLobbies.Where(lobby => lobby.Id == original.Id).ExecuteDeleteAsync(Cancellation));
        using HttpResponseMessage deleted = await host.PostAsJsonAsync("/api/lobbies", request, Cancellation);
        await AssertErrorAsync(deleted, HttpStatusCode.Conflict, "InvitationCreationExpired");
        Assert.NotEqual(original.Id, (await CreateLobbyAsync(host)).Id);
    }

    [Fact]
    public async Task JoinedLobbiesDoNotConsumeTheDirectInvitationWindow()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (Guid guestId, string guestToken) = await RegisterAndSignInAsync("guest");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateClient(guestToken);

        for (int i = 0; i < 5; i++)
        {
            LobbyResponse lobby = await CreateLobbyAsync(host);
            using HttpResponseMessage join = await guest.PostAsJsonAsync($"/api/lobbies/{lobby.Id}/join",
                new GameRevisionRequest(lobby.Revision), Cancellation);
            Assert.Equal(HttpStatusCode.OK, join.StatusCode);
            LobbyResponse joined = Assert.IsType<LobbyResponse>(await join.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
            await ApplyActionAsync(host, $"/api/games/{joined.GameId}", "resign", 0);
        }

        Assert.Equal(5, (await ListGamesAsync(host, "?status=Finished")).Items.Count);
        await CreateGameAsync(host, guestId);
    }

    [Fact]
    public async Task APrivateLinkKeepsItsTimeControlUntilJoin()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (_, string guestToken) = await RegisterAndSignInAsync("guest");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateClient(guestToken);
        CreateLobbyRequest request = new(NewInvitationRequestId(), "Blitz5");
        LobbyResponse lobby = await CreateLobbyAsync(host, request);
        Assert.Equal("Blitz5", lobby.TimeControl);
        using HttpResponseMessage mismatch = await host.PostAsJsonAsync("/api/lobbies", request with { TimeControl = null }, Cancellation);
        await AssertErrorAsync(mismatch, HttpStatusCode.Conflict, "CreationRequestConflict");
        Clock.Advance(TimeSpan.FromMinutes(1));

        string url = $"/api/lobbies/{lobby.Id}";
        Assert.Equal("Blitz5", (await guest.GetFromJsonAsync<LobbyResponse>(url, Cancellation))?.TimeControl);
        using HttpResponseMessage joined = await SendActionAsync(guest, url, "join", lobby.Revision);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        LobbyResponse result = Assert.IsType<LobbyResponse>(await joined.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        GameResponse active = (await ReadBoardAsync(guest, $"/api/games/{result.GameId}")).Game;
        Assert.Equal(Clock.GetUtcNow().AddMinutes(5), active.Clock!.TurnDeadline);
    }

    [Fact]
    public async Task GuestSessionOwnsTheSeatAndCanRecoverAfterTheLinkExpires()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient guest = CreateGuestClient();
        using HttpClient stranger = CreateGuestClient();
        LobbyResponse lobby = await CreateLobbyAsync(host, new(NewInvitationRequestId(), "Blitz5"));
        string link = $"/api/lobbies/{lobby.Id}";

        LobbyResponse preview = Assert.IsType<LobbyResponse>(await guest.GetFromJsonAsync<LobbyResponse>($"{link}/guest", Cancellation));
        Assert.Equal("host", preview.HostName);
        Assert.Equal("Blitz5", preview.TimeControl);
        Assert.Null(preview.GameId);
        using HttpResponseMessage unauthenticatedJoin = await SendActionAsync(guest, link, "join", preview.Revision);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticatedJoin.StatusCode);
        using HttpResponseMessage invalidName = await guest.PostAsJsonAsync("/api/guests/session",
            new CreateGuestSessionRequest(lobby.Id, "  "), Cancellation);
        await AssertErrorAsync(invalidName, HttpStatusCode.BadRequest, "InvalidGuestName");

        GuestProfile profile = await StartGuestAsync(guest, lobby.Id, "  Guest \"Knight\" \\ Ω  ");
        Assert.Equal("Guest \"Knight\" \\ Ω", profile.Username);
        await StartGuestAsync(stranger, lobby.Id, profile.Username);
        using HttpResponseMessage join = await SendActionAsync(guest, link, "join", preview.Revision);
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);
        LobbyResponse joined = Assert.IsType<LobbyResponse>(await join.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Guid gameId = Assert.IsType<Guid>(joined.GameId);
        string game = $"/api/games/{gameId}";
        GameBoardResponse aboard = await ReadBoardAsync(guest, game);
        Assert.Equal(profile.UserId, aboard.Game.BlackPlayerId);
        Assert.Equal(profile.Username, aboard.Game.BlackGuestName);
        Assert.Equal(new GameBoardPlayerResponse("host", false), aboard.WhitePlayer);
        Assert.Equal(new GameBoardPlayerResponse(profile.Username, true), aboard.BlackPlayer);
        Assert.Equal("Blitz5", aboard.Game.Clock?.TimeControl);
        Assert.Equal(profile.Username, Assert.Single((await ListGamesAsync(host, "?status=Active")).Items).OpponentName);

        JsonElement liveGrant = await guest.GetFromJsonAsync<JsonElement>("/api/guests/session/live", Cancellation);
        string proof = liveGrant.GetProperty("accessToken").GetString()!;
        using (ClientWebSocket otherSocket = new())
        {
            otherSocket.Options.SetRequestHeader("Cookie", stranger.DefaultRequestHeaders.GetValues("Cookie").Single());
            await Assert.ThrowsAsync<WebSocketException>(() => otherSocket.ConnectAsync(LiveUri(proof), Cancellation));
        }
        using (ClientWebSocket guestSocket = new())
        {
            guestSocket.Options.SetRequestHeader("Cookie", guest.DefaultRequestHeaders.GetValues("Cookie").Single());
            await ConnectLiveAsync(guestSocket, proof);
            JsonElement subscribed = await SubscribeAsync(guestSocket, gameId);
            Assert.False(subscribed.TryGetProperty("error", out _));
            Assert.Contains("My games requires an account.", (await SubscribeMyGamesAsync(guestSocket)).GetProperty("error").GetString());
        }

        using HttpResponseMessage otherPreview = await stranger.GetAsync($"{link}/guest", Cancellation);
        await AssertLobbyUnavailableAsync(otherPreview);
        using HttpResponseMessage otherBoard = await stranger.GetAsync($"{game}/board", Cancellation);
        await AssertErrorAsync(otherBoard, HttpStatusCode.NotFound, "NotFound");
        using HttpResponseMessage otherMove = await PlayAsync(stranger, game, "e7e5", 1);
        await AssertErrorAsync(otherMove, HttpStatusCode.NotFound, "NotFound");
        using HttpResponseMessage createLink = await guest.PostAsJsonAsync("/api/lobbies", new CreateLobbyRequest(NewInvitationRequestId()), Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, createLink.StatusCode);
        using HttpResponseMessage guestList = await guest.GetAsync("/api/games?status=Active", Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, guestList.StatusCode);
        using HttpResponseMessage guestQuickPlay = await guest.PostAsJsonAsync("/api/quick-play",
            new JoinQuickPlayRequest(NewQuickPlayRequestId()), Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, guestQuickPlay.StatusCode);

        GameResponse whiteMove = await MakeMoveAsync(host, game, "e2e4", aboard.Game.Revision);
        using (HttpRequestMessage crossOrigin = new(HttpMethod.Post, $"{game}/moves")
        {
            Content = JsonContent.Create(new PlayGameMoveRequest(whiteMove.Revision, "e7e5"))
        })
        {
            crossOrigin.Headers.Add("Sec-Fetch-Site", "same-site");
            using HttpResponseMessage denied = await guest.SendAsync(crossOrigin, Cancellation);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        GameResponse blackMove = await MakeMoveAsync(guest, game, "e7e5", whiteMove.Revision);
        GameResponse finished = await ApplyActionAsync(guest, game, "resign", blackMove.Revision);
        GameReplayResponse replay = await ReadReplayAsync(guest, game);
        Assert.Equal("Black", replay.ViewerColor);
        Assert.Equal(["e2e4", "e7e5"], replay.Moves.Select(move => move.Move));
        string pgn = await DownloadPgnAsync(guest, game);
        Assert.Contains("[White \"host\"]\n[Black \"Guest \\\"Knight\\\" \\\\ Ω\"]", pgn);
        using HttpResponseMessage deniedExport = await stranger.GetAsync($"{game}/pgn", Cancellation);
        await AssertErrorAsync(deniedExport, HttpStatusCode.NotFound, "NotFound");
        GameResponse offer = await ApplyActionAsync(host, game, "rematch/offer", finished.Revision);
        GameResponse rematched = await ApplyActionAsync(guest, game, "rematch/accept", offer.Revision);
        GameBoardResponse rematch = await ReadBoardAsync(guest, $"/api/games/{rematched.RematchGameId}");
        Assert.Equal(profile.UserId, rematch.Game.WhitePlayerId);
        Assert.Equal(profile.Username, rematch.Game.WhiteGuestName);
        Assert.Equal(aboard.BlackPlayer, rematch.WhitePlayer);
        Assert.Equal(aboard.WhitePlayer, rematch.BlackPlayer);

        Clock.Advance(TimeSpan.FromMinutes(6));
        LobbyResponse hostView = Assert.IsType<LobbyResponse>(await host.GetFromJsonAsync<LobbyResponse>(link, Cancellation));
        Assert.Equal(gameId, hostView.GameId);
        LobbyResponse guestView = Assert.IsType<LobbyResponse>(
            await guest.GetFromJsonAsync<LobbyResponse>($"{link}/guest", Cancellation));
        Assert.Equal(("Joined", gameId, profile.Username), (guestView.Status, guestView.GameId, guestView.GuestName));
        Assert.Equal("Black", (await ReadReplayAsync(guest, game)).ViewerColor);
        using HttpResponseMessage repeated = await SendActionAsync(guest, link, "join", preview.Revision);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(gameId, (await repeated.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation))?.GameId);

        Clock.Advance(TimeSpan.FromDays(29));
        using HttpResponseMessage renewed = await guest.GetAsync("/api/guests/session", Cancellation);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.True(renewed.Headers.Contains("Set-Cookie"));
        Assert.Equal(profile, await renewed.Content.ReadFromJsonAsync<GuestProfile>(Cancellation));
        Clock.Advance(TimeSpan.FromDays(1));
        using HttpResponseMessage expired = await stranger.GetAsync("/api/guests/session", Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);

        using HttpResponseMessage revoke = await guest.DeleteAsync("/api/guests/session", Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using HttpResponseMessage revokedPreview = await guest.GetAsync($"{link}/guest", Cancellation);
        await AssertLobbyUnavailableAsync(revokedPreview);
        using HttpResponseMessage revokedBoard = await guest.GetAsync($"{game}/board", Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedBoard.StatusCode);
        using HttpResponseMessage revokedReplay = await guest.GetAsync($"{game}/replay", Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedReplay.StatusCode);

        using HttpClient freshBrowser = CreateGuestClient();
        using HttpResponseMessage forwarded = await freshBrowser.GetAsync($"{link}/guest", Cancellation);
        await AssertLobbyUnavailableAsync(forwarded);
        using HttpResponseMessage replacement = await freshBrowser.PostAsJsonAsync("/api/guests/session",
            new CreateGuestSessionRequest(lobby.Id, profile.Username), Cancellation);
        await AssertLobbyUnavailableAsync(replacement);
        Assert.False(replacement.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task GuestAndAccountJoiningTogetherCanCreateOnlyOneGame()
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (_, string memberToken) = await RegisterAndSignInAsync("member");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient member = CreateClient(memberToken);
        using HttpClient guest = CreateGuestClient();
        LobbyResponse lobby = await CreateLobbyAsync(host);
        await StartGuestAsync(guest, lobby.Id, "Guest");
        string url = $"/api/lobbies/{lobby.Id}";

        HttpResponseMessage[] responses = await Task.WhenAll(
            SendActionAsync(guest, url, "join", lobby.Revision),
            SendActionAsync(member, url, "join", lobby.Revision));
        using HttpResponseMessage winner = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        using HttpResponseMessage loser = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NotFound);
        await AssertLobbyUnavailableAsync(loser);
        LobbyResponse joined = Assert.IsType<LobbyResponse>(await winner.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal(joined.GameId, Assert.Single((await ListGamesAsync(host, "?status=Active")).Items).Id);
    }

    [Fact]
    public async Task ParticipantBackfillPreservesBoardAndReplayAccessAcrossAGuestRematch()
    {
        (Guid hostId, string hostToken) = await RegisterAndSignInAsync("host");
        (Guid memberId, string memberToken) = await RegisterAndSignInAsync("member");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient member = CreateClient(memberToken);
        using HttpClient guest = CreateGuestClient();
        GameResponse direct = await CreateGameAsync(host, memberId);
        LobbyResponse lobby = await CreateLobbyAsync(host);
        GuestProfile profile = await StartGuestAsync(guest, lobby.Id, "Guest Knight");
        using HttpResponseMessage reply = await SendActionAsync(guest, $"/api/lobbies/{lobby.Id}", "join", lobby.Revision);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        LobbyResponse joined = Assert.IsType<LobbyResponse>(await reply.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Guid originalId = Assert.IsType<Guid>(joined.GameId);
        string originalUrl = $"/api/games/{originalId}";
        GameResponse move = await MakeMoveAsync(host, originalUrl, "e2e4", 0);
        GameResponse finished = await ApplyActionAsync(guest, originalUrl, "resign", move.Revision);
        GameResponse offered = await ApplyActionAsync(host, originalUrl, "rematch/offer", finished.Revision);
        GameResponse accepted = await ApplyActionAsync(guest, originalUrl, "rematch/accept", offered.Revision);
        Guid rematchId = Assert.IsType<Guid>(accepted.RematchGameId);
        string rematchUrl = $"/api/games/{rematchId}";

        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await database.Database.MigrateAsync("20261125163608_GameCreationOrigin", Cancellation);
        await database.Database.MigrateAsync(Cancellation);

        GameParticipant hostPlayer = GameParticipant.Account(hostId);
        GameParticipant guestPlayer = GameParticipant.Guest(profile.UserId);
        Dictionary<Guid, Game> saved = await database.Games.AsNoTracking().ToDictionaryAsync(game => game.Id, Cancellation);
        Assert.Equal((hostPlayer, GameParticipant.Account(memberId)), (saved[direct.Id].WhitePlayer, saved[direct.Id].BlackPlayer));
        Assert.Equal((hostPlayer, guestPlayer), (saved[originalId].WhitePlayer, saved[originalId].BlackPlayer));
        Assert.Equal((guestPlayer, hostPlayer), (saved[rematchId].WhitePlayer, saved[rematchId].BlackPlayer));
        Assert.Equal(rematchId, saved[originalId].RematchGameId);
        Assert.Equal(profile.Username, saved[originalId].BlackGuestName);
        Assert.Equal(profile.Username, saved[rematchId].WhiteGuestName);
        Assert.Equal(direct.Id, (await ReadBoardAsync(member, $"/api/games/{direct.Id}")).Game.Id);
        Assert.Equal(profile.UserId, (await ReadBoardAsync(guest, rematchUrl)).Game.WhitePlayerId);

        // A display name can be absent without transferring the seat to an account with that ID.
        await database.Games.Where(game => game.Id == originalId)
            .ExecuteUpdateAsync(update => update.SetProperty(game => game.BlackGuestName, (string?)null), Cancellation);
        await database.Games.Where(game => game.Id == rematchId)
            .ExecuteUpdateAsync(update => update.SetProperty(game => game.WhiteGuestName, (string?)null), Cancellation);
        AccessToken sameIdAccount = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>().Issue(profile.UserId, Guid.NewGuid());
        using HttpClient account = CreateClient(sameIdAccount.Value);
        foreach (string url in new[] { originalUrl, originalUrl + "/board", originalUrl + "/replay", rematchUrl + "/board" })
        {
            using HttpResponseMessage denied = await account.GetAsync(url, Cancellation);
            await AssertErrorAsync(denied, HttpStatusCode.NotFound, "NotFound");
        }
        using HttpResponseMessage deniedMove = await PlayAsync(account, rematchUrl, "e2e4", 0);
        await AssertErrorAsync(deniedMove, HttpStatusCode.NotFound, "NotFound");
        Assert.Empty((await ListGamesAsync(account, "?status=Active")).Items);
        Assert.Empty((await ListGamesAsync(account, "?status=Finished")).Items);
        GameListItemResponse hostRematch = Assert.Single((await ListGamesAsync(host, "?status=Active")).Items, item => item.Id == rematchId);
        Assert.True(hostRematch.OpponentIsGuest);
        Assert.Null(hostRematch.OpponentName);

        GameBoardResponse originalBoard = await ReadBoardAsync(guest, originalUrl);
        Assert.Null(originalBoard.Game.BlackGuestName);
        Assert.Equal(new GameBoardPlayerResponse(null, true), originalBoard.BlackPlayer);
        GameReplayResponse replay = await ReadReplayAsync(guest, originalUrl);
        Assert.Equal("Black", replay.ViewerColor);
        Assert.Equal("e2e4", Assert.Single(replay.Moves).Move);
        Assert.Contains("e2e4", (await ReadBoardAsync(guest, rematchUrl)).LegalMoves);
        await MakeMoveAsync(guest, rematchUrl, "e2e4", 0);
    }

    [Fact]
    public async Task AnActiveGuestCannotClaimASecondLobbySeat()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first-host");
        (_, string secondToken) = await RegisterAndSignInAsync("second-host");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        using HttpClient guest = CreateGuestClient();
        LobbyResponse original = await CreateLobbyAsync(first);
        LobbyResponse other = await CreateLobbyAsync(second);
        await StartGuestAsync(guest, original.Id, "Guest player");
        using HttpResponseMessage joined = await SendActionAsync(guest, $"/api/lobbies/{original.Id}", "join", original.Revision);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        LobbyResponse started = Assert.IsType<LobbyResponse>(await joined.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));

        using HttpResponseMessage blocked = await SendActionAsync(guest, $"/api/lobbies/{other.Id}", "join", other.Revision);
        await AssertErrorAsync(blocked, HttpStatusCode.Conflict, "PlayerAlreadyPlaying");
        Assert.Equal(other, await second.GetFromJsonAsync<LobbyResponse>($"/api/lobbies/{other.Id}", Cancellation));
        Assert.Equal(started.GameId, Assert.Single((await ListGamesAsync(first, "?status=Active")).Items).Id);
    }

    private HttpClient CreateGuestClient()
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Add("X-ChessRealms-Web", "1");
        return client;
    }

    private async Task AssertLobbyUnavailableAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        JsonElement payload = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        JsonProperty error = Assert.Single(payload.EnumerateObject());
        Assert.Equal("code", error.Name);
        Assert.Equal("NotFound", error.Value.GetString());
    }

    private async Task<GuestProfile> StartGuestAsync(HttpClient client, Guid lobbyId, string name)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/guests/session",
            new CreateGuestSessionRequest(lobbyId, name), Cancellation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        string cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Equal("__Host-ChessRealms.Guest", cookie.Split('=', 2)[0]);
        Assert.True(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        Assert.True(cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
        Assert.True(cookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));
        client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie.Split(';')[0]);
        return Assert.IsType<GuestProfile>(await response.Content.ReadFromJsonAsync<GuestProfile>(Cancellation));
    }
}
