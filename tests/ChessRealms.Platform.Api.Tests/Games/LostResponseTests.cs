using System.Net;
using System.Net.Http.Json;

using ChessRealms.Platform.Api.Controllers;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class LostResponseTests : GameApiTestBase
{
    [Fact]
    public async Task ReplayingCreationAfterRestartFindsTheGameTheRecipientAlreadyAccepted()
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        CreateGameRequest request = new(recipientId, NewInvitationRequestId());
        await DiscardSuccessAsync(sender.PostAsJsonAsync("/api/games", request, Cancellation), HttpStatusCode.Created);

        Guid id = Assert.Single((await ListGamesAsync(recipient)).Items).Id;
        GameResponse accepted = await AcceptGameAsync(recipient, $"/api/games/{id}");
        await RestartApiAsync();

        using HttpClient reconnected = CreateClient(senderToken);
        using HttpResponseMessage replay = await reconnected.PostAsJsonAsync("/api/games", request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(accepted, await replay.Content.ReadFromJsonAsync<GameResponse>(Cancellation));
        Assert.Equal(id, Assert.Single((await ListGamesAsync(reconnected, "?status=Active")).Items).Id);
        Assert.Empty((await ListGamesAsync(reconnected)).Items);
    }

    [Fact]
    public async Task ReplayingJoinRecoversAnInterveningOfferWithoutExtendingItsDeadline()
    {
        (_, string firstToken) = await RegisterAndSignInAsync("first");
        (_, string secondToken) = await RegisterAndSignInAsync("second");
        using HttpClient first = CreateClient(firstToken);
        using HttpClient second = CreateClient(secondToken);
        Guid id = NewQuickPlayRequestId();
        await DiscardSuccessAsync(first.PostAsJsonAsync("/api/quick-play", new JoinQuickPlayRequest(id), Cancellation),
            HttpStatusCode.OK);

        QuickPlayResponse paired = await JoinQuickPlayAsync(second, NewQuickPlayRequestId());
        QuickPlayOfferResponse offer = Assert.IsType<QuickPlayOfferResponse>(paired.Offer);
        Clock.Advance(TimeSpan.FromSeconds(5));
        await RestartApiAsync();

        using HttpClient reconnected = CreateClient(firstToken);
        QuickPlayResponse recovered = await JoinQuickPlayAsync(reconnected, id);
        Assert.Equal(id, recovered.Id);
        Assert.Equal("Offered", recovered.Status);
        Assert.Equal(offer.Id, recovered.Offer?.Id);
        Assert.Equal(offer.Deadline, recovered.Offer?.Deadline);
        Assert.Equal(recovered, await ReadQuickPlayAsync(reconnected));
    }

    [Fact]
    public async Task BoardHistoryReconcilesALostMoveEvenAfterTheOpponentReplies()
    {
        (_, string whiteToken) = await RegisterAndSignInAsync("white");
        (Guid blackId, string blackToken) = await RegisterAndSignInAsync("black");
        using HttpClient white = CreateClient(whiteToken);
        using HttpClient black = CreateClient(blackToken);
        GameResponse pending = await CreateGameAsync(white, blackId);
        string url = $"/api/games/{pending.Id}";
        GameResponse active = await AcceptGameAsync(black, url);
        await DiscardSuccessAsync(PlayAsync(white, url, "e2e4", active.Revision), HttpStatusCode.OK);

        GameBoardResponse observed = await ReadBoardAsync(black, url);
        await MakeMoveAsync(black, url, "e7e5", observed.Game.Revision);
        using HttpResponseMessage repeat = await PlayAsync(white, url, "e2e4", active.Revision);
        await AssertErrorAsync(repeat, HttpStatusCode.Conflict, "RevisionConflict");

        GameBoardResponse board = await ReadBoardAsync(white, url);
        Assert.Equal(active.Revision + 2, board.Game.Revision);
        Assert.Equal(["e2e4", "e7e5"], board.Moves);
    }

    // Establish success at the HTTP boundary but give recovery no status, Location or body.
    private static async Task DiscardSuccessAsync(Task<HttpResponseMessage> send, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await send;
        Assert.Equal(expected, response.StatusCode);
    }
}
