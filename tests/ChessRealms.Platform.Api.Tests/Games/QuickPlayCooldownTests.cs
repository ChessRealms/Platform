using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ChessRealms.Platform.Api.Controllers;
using ChessRealms.Platform.Infrastructure.Games;
using ChessRealms.Platform.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace ChessRealms.Platform.Api.Tests.Games;

public sealed class QuickPlayCooldownTests : GameApiTestBase
{
    private const string CooldownHeader = "X-Quick-Play-Cooldown-Until";

    [Fact]
    public async Task TwoDeclinesAndAMissBlockConcurrentJoinsUntilTheExactDeadline()
    {
        (_, string playerToken) = await RegisterAndSignInAsync("player");
        (_, string otherToken) = await RegisterAndSignInAsync("other");
        using HttpClient player = CreateClient(playerToken);
        using HttpClient secondTab = CreateClient(playerToken);
        using HttpClient other = CreateClient(otherToken);

        await JoinQuickPlayAsync(player, NewQuickPlayRequestId());
        await JoinQuickPlayAsync(other, NewQuickPlayRequestId());
        QuickPlayResponse initial = await ReadQuickPlayAsync(player);
        await RespondToQuickPlayAsync(player, initial.Offer!.Id, "decline");
        QuickPlayResponse next = await JoinQuickPlayAsync(player, NewQuickPlayRequestId(), initial.Id);
        await RespondToQuickPlayAsync(player, next.Offer!.Id, "decline");
        QuickPlayResponse third = await JoinQuickPlayAsync(player, NewQuickPlayRequestId(), next.Id);
        QuickPlayOfferResponse offer = Assert.IsType<QuickPlayOfferResponse>(third.Offer);
        await RespondToQuickPlayAsync(other, offer.Id);
        Clock.Advance(offer.Deadline - Clock.GetUtcNow());
        DateTimeOffset until = Clock.GetUtcNow().AddSeconds(60);

        await Task.WhenAll(AssertCooldownAsync(player, third.Id, until, 60), AssertCooldownAsync(secondTab, third.Id, until, 60));
        using HttpResponseMessage current = await secondTab.GetAsync("/api/quick-play", Cancellation);
        Assert.Equal(until, ReadDeadline(current));
        Assert.Equal("Expired", (await JoinQuickPlayAsync(player, third.Id, next.Id)).Status);
        using HttpResponseMessage otherState = await other.GetAsync("/api/quick-play", Cancellation);
        Assert.False(otherState.Headers.Contains(CooldownHeader));

        Clock.Advance(TimeSpan.FromMilliseconds(59_001));
        await AssertCooldownAsync(player, third.Id, until, 1);
        Clock.Advance(TimeSpan.FromMilliseconds(999));
        using HttpResponseMessage ended = await player.GetAsync("/api/quick-play", Cancellation);
        Assert.False(ended.Headers.Contains(CooldownHeader));
        Assert.Equal(third.Id, (await ended.Content.ReadFromJsonAsync<QuickPlayResponse>(Cancellation))?.Id);

        QuickPlayResponse[] resumed = await Task.WhenAll(
            JoinQuickPlayAsync(player, NewQuickPlayRequestId(), third.Id),
            JoinQuickPlayAsync(secondTab, NewQuickPlayRequestId(), third.Id));
        Assert.Equal(resumed[0].Id, resumed[1].Id);
        Assert.Equal("Waiting", resumed[0].Status);
        Assert.NotEqual(third.Id, resumed[0].Id);
    }

    [Fact]
    public async Task CooldownIsVisibleWithoutATicketAndOnlyPostDeadlineOutcomesCountAgain()
    {
        (Guid playerId, string token) = await RegisterAndSignInAsync("player");
        using HttpClient player = CreateClient(token);
        DateTimeOffset start = Clock.GetUtcNow();
        DateTimeOffset until = start.AddSeconds(60);
        await AddOutcomesAsync(playerId, start.AddMinutes(-3), start.AddMinutes(-2), start.AddMinutes(-1));
        await AssertCooldownAsync(player, null, until, 60);
        using HttpResponseMessage read = await player.GetAsync("/api/quick-play", Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        Assert.Equal(until, ReadDeadline(read));

        Clock.Advance(TimeSpan.FromSeconds(61));
        await AddOutcomesAsync(playerId, until.AddMilliseconds(-1), until, until.AddMilliseconds(1));
        QuickPlayResponse admitted = await JoinQuickPlayAsync(player, NewQuickPlayRequestId());
        Assert.Equal("Waiting", admitted.Status);
        using HttpResponseMessage cancelled = await player.PostAsync($"/api/quick-play/{admitted.Id}/cancel", null, Cancellation);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        await AddOutcomesAsync(playerId, Clock.GetUtcNow());
        DateTimeOffset nextUntil = Clock.GetUtcNow().AddSeconds(60);
        await AssertCooldownAsync(player, admitted.Id, nextUntil, 60);
        Clock.Advance(nextUntil.AddMinutes(10).AddMilliseconds(-1) - Clock.GetUtcNow());
        await RunCleanupAsync();
        Assert.Equal(1, await CountCooldownsAsync());
        Clock.Advance(TimeSpan.FromMilliseconds(1));
        await RunCleanupAsync();
        Assert.Equal(0, await CountCooldownsAsync());
    }

    [Fact]
    public async Task AnOutcomeAtTheTenMinuteBoundaryDoesNotTriggerCooldown()
    {
        (Guid playerId, string token) = await RegisterAndSignInAsync("player");
        using HttpClient player = CreateClient(token);
        DateTimeOffset now = Clock.GetUtcNow();
        await AddOutcomesAsync(playerId, now.AddMinutes(-10), now.AddMinutes(-6), now);
        Assert.Equal("Waiting", (await JoinQuickPlayAsync(player, NewQuickPlayRequestId())).Status);
        Assert.Equal(0, await CountCooldownsAsync());
    }

    private async Task AssertCooldownAsync(HttpClient client, Guid? previousTicketId, DateTimeOffset until, int retryAfter)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/quick-play",
            new JoinQuickPlayRequest(NewQuickPlayRequestId(), previousTicketId), Cancellation);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        JsonElement payload = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal("QuickPlayCooldown", payload.GetProperty("code").GetString());
        Assert.Equal(until, payload.GetProperty("cooldownUntil").GetDateTimeOffset());
        Assert.Equal(until, ReadDeadline(response));
        Assert.Equal(TimeSpan.FromSeconds(retryAfter), response.Headers.RetryAfter?.Delta);
    }

    private static DateTimeOffset ReadDeadline(HttpResponseMessage response) =>
        DateTimeOffset.Parse(Assert.Single(response.Headers.GetValues(CooldownHeader)), CultureInfo.InvariantCulture);

    private async Task AddOutcomesAsync(Guid playerId, params DateTimeOffset[] times)
    {
        await using AsyncServiceScope scope = CreateScope();
        PlatformDbContext database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        foreach (DateTimeOffset time in times)
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "QuickPlayCooldownOutcomes" ("PlayerId", "OfferId", "Kind", "OccurredAt")
                VALUES ({playerId}, {Guid.NewGuid()}, 'Declined', {time})
                """, Cancellation);
        }
    }

    private async Task RunCleanupAsync()
    {
        await using AsyncServiceScope scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<QuickPlayCleanup>().RunBatchAsync(Cancellation);
    }

    private async Task<int> CountCooldownsAsync()
    {
        await using AsyncServiceScope scope = CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database
            .SqlQueryRaw<int>("""SELECT count(*)::integer AS "Value" FROM "QuickPlayCooldowns" """).SingleAsync(Cancellation);
    }
}
