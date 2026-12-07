using System.Net;

using ChessRealms.Platform.Api.Contracts.Games.V1;
using ChessRealms.Platform.Api.Controllers;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class GameBoardProtobufTests : GameApiTestBase
{
    [Fact]
    public async Task ParticipantsReceiveFramesStateOnlyChangesAndSnapshotRecovery()
    {
        (Guid whiteId, string whiteToken) = await RegisterAndSignInAsync("white");
        (Guid blackId, string blackToken) = await RegisterAndSignInAsync("black");
        (_, string outsiderToken) = await RegisterAndSignInAsync("outsider");
        using HttpClient white = CreateClient(whiteToken);
        using HttpClient black = CreateClient(blackToken);
        using HttpClient outsider = CreateClient(outsiderToken);
        GameResponse pending = await CreateGameAsync(white, blackId);
        string url = $"/api/games/{pending.Id}";
        await AcceptGameAsync(black, url);

        BoardResponse initial = await ReadProtobufBoardAsync(white, url);
        Assert.Equal(1UL, initial.Revision);
        Assert.Equal(0UL, initial.Ply);
        Assert.Equal(whiteId.ToString("D"), initial.Snapshot.WhitePlayer.Id);
        Assert.Equal("black", initial.Snapshot.BlackPlayer.DisplayName);
        Assert.Empty(initial.Snapshot.History);
        Assert.Contains("e2e4", initial.State.LegalMoves);

        await MakeMoveAsync(white, url, "e2e4", 1);
        BoardResponse first = await ReadProtobufBoardAsync(black, url, "?afterRevision=1&afterPly=0");
        Assert.Equal(2UL, first.Revision);
        Assert.Equal(0UL, first.BasePly);
        Assert.Equal(1UL, first.Ply);
        Assert.Null(first.Snapshot);
        Assert.Equal(new MoveFrame { Move = "e2e4", San = "e4" }, Assert.Single(first.Frames));
        Assert.Equal("Black", first.State.SideToMove);
        Assert.Contains("e7e5", first.State.LegalMoves);
        Assert.Empty((await ReadProtobufBoardAsync(white, url, "?afterRevision=1&afterPly=0")).State.LegalMoves);

        using HttpResponseMessage unchanged = await RequestProtobufBoardAsync(black, url, "?afterRevision=2&afterPly=1");
        Assert.Equal(HttpStatusCode.NoContent, unchanged.StatusCode);
        Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync(Cancellation));
        Assert.Contains("Accept", unchanged.Headers.Vary);

        await MakeMoveAsync(black, url, "e7e5", 2);
        await MakeMoveAsync(white, url, "g1f3", 3);
        BoardResponse missed = await ReadProtobufBoardAsync(white, url, "?afterRevision=2&afterPly=1");
        Assert.Equal(4UL, missed.Revision);
        Assert.Equal(1UL, missed.BasePly);
        Assert.Equal(3UL, missed.Ply);
        Assert.Collection(missed.Frames,
            frame => Assert.Equal(new MoveFrame { Move = "e7e5", San = "e5" }, frame),
            frame => Assert.Equal(new MoveFrame { Move = "g1f3", San = "Nf3" }, frame));

        GameResponse offered = await ApplyActionAsync(white, url, "draw/offer", 4);
        BoardResponse stateOnly = await ReadProtobufBoardAsync(black, url, "?afterRevision=4&afterPly=3");
        Assert.Equal((ulong)offered.Revision, stateOnly.Revision);
        Assert.Equal(3UL, stateOnly.BasePly);
        Assert.Equal(3UL, stateOnly.Ply);
        Assert.Empty(stateOnly.Frames);
        Assert.Null(stateOnly.Snapshot);
        Assert.Equal("White", stateOnly.State.DrawOfferedBy);

        BoardResponse snapshot = await ReadProtobufBoardAsync(white, url);
        Assert.Equal(snapshot, await ReadProtobufBoardAsync(white, url, "?afterRevision=5&afterPly=99"));
        Assert.Equal(snapshot, await ReadProtobufBoardAsync(white, url, "?afterRevision=5&afterPly=2"));
        Assert.Equal(snapshot, await ReadProtobufBoardAsync(white, url, "?afterRevision=99&afterPly=3"));
        Assert.Empty(snapshot.Frames);
        Assert.Equal(offered.Fen, snapshot.Snapshot.Fen);
        Assert.Equal(["e2e4", "e7e5", "g1f3"], snapshot.Snapshot.History.Select(entry => entry.Move));

        using HttpResponseMessage forbidden = await RequestProtobufBoardAsync(outsider, url, "?afterRevision=1&afterPly=0");
        await AssertErrorAsync(forbidden, HttpStatusCode.NotFound, "NotFound");
        Assert.Equal(offered.Fen, (await ReadBoardAsync(white, url)).Game.Fen);
    }

    [Fact]
    public async Task ProtobufCursorsMustBePairedSafeNonnegativeIntegers()
    {
        (_, string whiteToken) = await RegisterAndSignInAsync("white");
        (Guid blackId, string blackToken) = await RegisterAndSignInAsync("black");
        using HttpClient white = CreateClient(whiteToken);
        using HttpClient black = CreateClient(blackToken);
        GameResponse game = await CreateGameAsync(white, blackId);
        string url = $"/api/games/{game.Id}";
        await AcceptGameAsync(black, url);

        foreach (string query in new[] { "?afterPly=0", "?afterRevision=1", "?afterRevision=&afterPly=0",
                     "?afterRevision=1&afterPly=-1", "?afterRevision=1&afterPly=9007199254740992",
                     "?afterRevision=1&afterPly=0&afterPly=1" })
        {
            using HttpResponseMessage response = await RequestProtobufBoardAsync(white, url, query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using HttpResponseMessage legacy = await white.GetAsync($"{url}/board?afterPly=invalid", Cancellation);
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        Assert.Equal("application/json", legacy.Content.Headers.ContentType?.MediaType);
    }
}
