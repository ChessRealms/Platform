using System.Net;
using System.Net.Http.Json;

using ChessRealms.Platform.Api.Controllers;
using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;
using ChessRealms.Platform.Infrastructure.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class InvitationRetentionTests : GameApiTestBase
{
    [Theory]
    [InlineData("decline", "Declined")]
    [InlineData("cancel", "Cancelled")]
    [InlineData(null, "Expired")]
    public async Task DirectInvitationDisappearsForBothPlayersExactlyOneDayAfterClosing(string? action, string status)
    {
        (_, string senderToken) = await RegisterAndSignInAsync("sender");
        (Guid recipientId, string recipientToken) = await RegisterAndSignInAsync("recipient");
        using HttpClient sender = CreateClient(senderToken);
        using HttpClient recipient = CreateClient(recipientToken);
        GameResponse invitation = await CreateGameAsync(sender, recipientId);
        string url = $"/api/games/{invitation.Id}";
        Clock.Advance(TimeSpan.FromMinutes(action is null ? 5 : 2));
        if (action is not null)
        {
            await ApplyActionAsync(action == "cancel" ? sender : recipient, url, action, invitation.Revision);
        }

        Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMilliseconds(1));
        foreach (HttpClient player in new[] { sender, recipient })
        {
            GameListItemResponse closed = Assert.Single((await ListGamesAsync(player, "?status=ClosedInvitations")).Items);
            Assert.Equal((invitation.Id, status), (closed.Id, closed.Status));
            using HttpResponseMessage read = await player.GetAsync(url, Cancellation);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal(status, (await ReadBoardAsync(player, url)).Game.Status);
        }
        if (action is null)
        {
            using HttpResponseMessage expired = await SendActionAsync(recipient, url, "accept", invitation.Revision);
            await AssertErrorAsync(expired, HttpStatusCode.Gone, "InvitationExpired");
        }

        Clock.Advance(TimeSpan.FromMilliseconds(1));
        foreach (HttpClient player in new[] { sender, recipient })
        {
            Assert.Empty((await ListGamesAsync(player, "?status=ClosedInvitations")).Items);
            using HttpResponseMessage read = await player.GetAsync(url, Cancellation);
            await AssertErrorAsync(read, HttpStatusCode.NotFound, "NotFound");
            using HttpResponseMessage board = await RequestProtobufBoardAsync(player, url);
            await AssertErrorAsync(board, HttpStatusCode.NotFound, "NotFound");
        }
        using HttpResponseMessage accept = await SendActionAsync(recipient, url, "accept", invitation.Revision);
        using HttpResponseMessage decline = await SendActionAsync(recipient, url, "decline", invitation.Revision);
        using HttpResponseMessage cancel = await SendActionAsync(sender, url, "cancel", invitation.Revision);
        await AssertErrorAsync(accept, HttpStatusCode.NotFound, "NotFound");
        await AssertErrorAsync(decline, HttpStatusCode.NotFound, "NotFound");
        await AssertErrorAsync(cancel, HttpStatusCode.NotFound, "NotFound");
        await using AsyncServiceScope check = CreateScope();
        Assert.True(await check.ServiceProvider.GetRequiredService<PlatformDbContext>().Games
            .AnyAsync(game => game.Id == invitation.Id, Cancellation));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnusedLobbyDisappearsOneDayAfterClosingEvenBeforeCleanup(bool cancelled)
    {
        (_, string hostToken) = await RegisterAndSignInAsync("host");
        (_, string visitorToken) = await RegisterAndSignInAsync("visitor");
        using HttpClient host = CreateClient(hostToken);
        using HttpClient visitor = CreateClient(visitorToken);
        using HttpClient guest = CreateClient();
        LobbyResponse lobby = await CreateLobbyAsync(host);
        string url = $"/api/lobbies/{lobby.Id}";
        Clock.Advance(TimeSpan.FromMinutes(cancelled ? 2 : 5));
        if (cancelled)
        {
            using HttpResponseMessage closed = await SendActionAsync(host, url, "cancel", lobby.Revision);
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        }

        Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMilliseconds(1));
        string status = cancelled ? "Cancelled" : "Expired";
        GameListItemResponse listed = Assert.Single((await ListGamesAsync(host, "?status=ClosedInvitations")).Items);
        Assert.Equal((lobby.Id, status), (listed.Id, listed.Status));
        Assert.Empty((await ListGamesAsync(visitor, "?status=ClosedInvitations")).Items);
        using HttpResponseMessage preview = await guest.GetAsync(url + "/guest", Cancellation);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        LobbyResponse guestLobby = Assert.IsType<LobbyResponse>(await preview.Content.ReadFromJsonAsync<LobbyResponse>(Cancellation));
        Assert.Equal(status, guestLobby.Status);
        if (!cancelled)
        {
            using HttpResponseMessage expired = await SendActionAsync(visitor, url, "join", lobby.Revision);
            await AssertErrorAsync(expired, HttpStatusCode.Gone, "InvitationExpired");
        }

        Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Empty((await ListGamesAsync(host, "?status=ClosedInvitations")).Items);
        using HttpResponseMessage read = await host.GetAsync(url, Cancellation);
        using HttpResponseMessage guestRead = await guest.GetAsync(url + "/guest", Cancellation);
        using HttpResponseMessage join = await SendActionAsync(visitor, url, "join", lobby.Revision);
        using HttpResponseMessage cancel = await SendActionAsync(host, url, "cancel", lobby.Revision);
        foreach (HttpResponseMessage response in new[] { read, guestRead, join, cancel })
        {
            await AssertErrorAsync(response, HttpStatusCode.NotFound, "NotFound");
        }
        await using AsyncServiceScope check = CreateScope();
        Assert.True(await check.ServiceProvider.GetRequiredService<PlatformDbContext>().PrivateLobbies
            .AnyAsync(row => row.Id == lobby.Id, Cancellation));
    }

    [Fact]
    public async Task CleanupUsesBoundedBatchesAndSkipsInvitationsWithUncommittedActivation()
    {
        await using AsyncServiceScope write = CreateScope();
        PlatformDbContext database = write.ServiceProvider.GetRequiredService<PlatformDbContext>();
        GamePosition position = write.ServiceProvider.GetRequiredService<IGameRules>().StartingPosition();
        DateTimeOffset now = Clock.GetUtcNow();
        Guid host = Guid.NewGuid();
        Guid opponent = Guid.NewGuid();
        Game direct = new(host, opponent, position, now);
        PrivateLobby link = new(host, NewInvitationRequestId(), now);
        database.Games.Add(direct);
        database.PrivateLobbies.Add(link);
        for (int i = 0; i < 101; i++)
        {
            Game unused = new(host, opponent, position, now);
            PrivateLobby unusedLink = new(host, NewInvitationRequestId(), now);
            if (i % 2 == 0)
            {
                Assert.Equal(GameError.None, unused.Decline(unused.BlackPlayer, 0, now.AddMinutes(1)));
                Assert.Equal(GameError.None, unusedLink.Cancel(host, 0, now.AddMinutes(2)));
            }
            database.Games.Add(unused);
            database.PrivateLobbies.Add(unusedLink);
        }
        await database.SaveChangesAsync(Cancellation);

        await using var activation = await database.Database.BeginTransactionAsync(Cancellation);
        Assert.Equal(GameError.None, direct.Accept(direct.BlackPlayer, 0, now.AddMinutes(1)));
        GameParticipant joiner = GameParticipant.Account(Guid.NewGuid());
        Assert.Equal(GameError.None, link.Join(joiner, null, 0, now.AddMinutes(1), position, out Game? lobbyGame));
        Game joinedGame = Assert.IsType<Game>(lobbyGame);
        database.Games.Add(joinedGame);
        await database.SaveChangesAsync(Cancellation);
        Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(5));

        await using AsyncServiceScope cleaning = CreateScope();
        InvitationCleanup cleanup = cleaning.ServiceProvider.GetRequiredService<InvitationCleanup>();
        PlatformDbContext remaining = cleaning.ServiceProvider.GetRequiredService<PlatformDbContext>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        Assert.True(await cleanup.RunBatchAsync(timeout.Token));
        Assert.Equal(2, await remaining.Games.CountAsync(Cancellation));
        Assert.Equal(2, await remaining.PrivateLobbies.CountAsync(Cancellation));
        Assert.False(await cleanup.RunBatchAsync(timeout.Token));
        Assert.Equal(direct.Id, await remaining.Games.Select(game => game.Id).SingleAsync(Cancellation));
        Assert.Equal(link.Id, await remaining.PrivateLobbies.Select(lobby => lobby.Id).SingleAsync(Cancellation));

        await activation.CommitAsync(Cancellation);
        IGameRules rules = write.ServiceProvider.GetRequiredService<IGameRules>();
        Assert.Equal(GameError.None, joinedGame.Resign(joiner, joinedGame.Revision, Clock.GetUtcNow(),
            rules.HasInsufficientMatingMaterial));
        await database.SaveChangesAsync(Cancellation);
        Assert.False(await cleanup.RunBatchAsync(timeout.Token));
        Assert.Equal(GameStatus.Active, await remaining.Games.Where(game => game.Id == direct.Id)
            .Select(game => game.Status).SingleAsync(Cancellation));
        Assert.True(await remaining.Games.AnyAsync(game => game.Id == joinedGame.Id && game.Status == GameStatus.Finished, Cancellation));
        Assert.Equal(joinedGame.Id, await remaining.PrivateLobbies.Where(lobby => lobby.Id == link.Id)
            .Select(lobby => lobby.GameId).SingleAsync(Cancellation));
    }

    [Fact]
    public async Task MigrationSuppliesACutoffForClosedDirectInvitationsWithoutAnOriginalDeadline()
    {
        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        GamePosition position = scope.ServiceProvider.GetRequiredService<IGameRules>().StartingPosition();
        DateTimeOffset created = Clock.GetUtcNow().AddHours(-25);
        Game old = new(Guid.NewGuid(), Guid.NewGuid(), position, created);
        Game undated = new(Guid.NewGuid(), Guid.NewGuid(), position, created);
        Assert.Equal(GameError.None, old.Cancel(old.WhitePlayer, 0, created));
        Assert.Equal(GameError.None, undated.Cancel(undated.WhitePlayer, 0, created));
        database.Games.AddRange(old, undated);
        database.Entry(old).Property(game => game.InvitationExpiresAt).CurrentValue = null;
        database.Entry(undated).Property(game => game.InvitationExpiresAt).CurrentValue = null;
        database.Entry(undated).Property(game => game.CreatedAt).CurrentValue = null;
        await database.SaveChangesAsync(Cancellation);
        await database.Database.MigrateAsync("20261211051905_QuickPlayRetention", Cancellation);
        DateTimeOffset before = await database.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT statement_timestamp() AS "Value" """).SingleAsync(Cancellation);
        await database.Database.MigrateAsync(Cancellation);
        DateTimeOffset after = await database.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT statement_timestamp() AS "Value" """).SingleAsync(Cancellation);
        Dictionary<Guid, DateTimeOffset?> closed = await database.Games.AsNoTracking().ToDictionaryAsync(game => game.Id,
            game => game.InvitationClosedAt, Cancellation);
        Assert.Equal(created + Game.InvitationLifetime, closed[old.Id]);
        Assert.InRange(Assert.IsType<DateTimeOffset>(closed[undated.Id]), before, after);
    }
}
