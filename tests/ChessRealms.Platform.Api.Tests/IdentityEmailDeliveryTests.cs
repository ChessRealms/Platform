using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

using ChessRealms.Platform.Api.Controllers;
using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Api.Tests;

public sealed class IdentityEmailDeliveryTests : IAsyncLifetime
{
    private const string Email = "player@example.test";
    private const string Password = "Synthetic-password9!";
    private const string StatusUrl = "/api/identity/email-confirmation";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
    private readonly TestClock _clock = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync(Cancellation);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        using RSA key = RSA.Create(2048);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = _postgres.GetConnectionString(),
            ["Identity:PasswordReset:ResetUrl"] = "https://example.test/reset",
            ["Identity:Jwt:SigningKeyId"] = "email-test",
            ["Identity:Jwt:PrivateKeyPem"] = key.ExportPkcs8PrivateKeyPem()
        });
        // Read seeded rows without starting the dispatch or cleanup workers.
        builder.AddPlatformIdentity();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddScoped<IdentityEmailCleanup>();
        builder.Services.AddIdentityAuthentication(builder.Configuration);
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("PasswordReset", limiter =>
        {
            limiter.PermitLimit = 30;
            limiter.Window = TimeSpan.FromMinutes(1);
        }));
        builder.Services.AddControllers().AddApplicationPart(typeof(IdentityController).Assembly);
        _app = builder.Build();
        _app.UseRateLimiter();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.MigrateAsync(Cancellation);
        await _app.StartAsync(Cancellation);
        _client = new() { BaseAddress = new Uri(Assert.Single(_app.Urls)) };
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task SessionsShareTheLatestRequestAndItsOriginalCooldownThroughRecoveryAndConfirmation()
    {
        await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var registration = await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new(Email, "player", Password), Cancellation);
        string first = registration.EmailConfirmation!.SessionToken!;
        var latest = await database.EmailConfirmationDeliveries.SingleAsync(Cancellation);
        DateTimeOffset deadline = latest.CreatedAt.AddMinutes(1);
        latest.Status = "Processing";
        latest.LeaseUntil = deadline;
        latest.AttemptCount = 1;
        ConfirmationEmailDeliveryAttempt attempt = new()
        {
            DeliveryId = latest.Id, AttemptNumber = 1, StartedAt = latest.CreatedAt
        };
        database.EmailConfirmationDeliveryAttempts.Add(attempt);
        await database.SaveChangesAsync(Cancellation);

        using var login = await _client.PostAsJsonAsync("/api/identity/login", new LoginRequest(Email, Password), Cancellation);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        JsonElement metadata = (await login.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("emailConfirmation");
        AssertMetadata(metadata, "Queued", deadline);
        string second = metadata.GetProperty("sessionToken").GetString()!;
        Assert.NotEqual(first, second);
        await CheckSessionAsync(first, "EmailNotConfirmed", "Queued", deadline);
        await CheckSessionAsync(second, "RateLimited", "Queued", deadline, resend: true);

        _clock.Advance(TimeSpan.FromSeconds(10));
        latest.Status = "Queued";
        latest.LeaseUntil = null;
        latest.AvailableAt = deadline.AddMinutes(5);
        attempt.FinishedAt = _clock.GetUtcNow();
        attempt.Outcome = EmailAcceptance.Unknown;
        attempt.Reason = EmailDeliveryReason.TransportInterrupted;
        await database.SaveChangesAsync(Cancellation);
        await CheckSessionAsync(second, "EmailNotConfirmed", "Queued", deadline);

        latest.Status = "Uncertain";
        latest.OutcomeReason = EmailDeliveryReason.Superseded;
        latest.AvailableAt = null;
        latest.ProcessedAt = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromSeconds(5));
        database.EmailConfirmationDeliveries.Add(new()
        {
            UserId = latest.UserId, Status = "Sent", CreatedAt = latest.CreatedAt.AddMinutes(-2),
            ProcessedAt = _clock.GetUtcNow()
        });
        await database.SaveChangesAsync(Cancellation);
        await CheckSessionAsync(first, "EmailNotConfirmed", "Uncertain", deadline);
        await CheckSessionAsync(second, "RateLimited", "Uncertain", deadline, resend: true);
        await CheckSessionAsync(new string('x', 43), "InvalidSession");

        (await database.Users.SingleAsync(Cancellation)).EmailConfirmed = true;
        await database.SaveChangesAsync(Cancellation);
        await CheckSessionAsync(first, "EmailConfirmed", "Uncertain");
        await CheckSessionAsync(second, "EmailConfirmed", "Uncertain", resend: true);
        Assert.Equal("Uncertain", (await database.EmailConfirmationDeliveries.AsNoTracking()
            .SingleAsync(d => d.Id == latest.Id, Cancellation)).Status);
        Assert.Equal(EmailAcceptance.Unknown, (await database.EmailConfirmationDeliveryAttempts.AsNoTracking()
            .SingleAsync(Cancellation)).Outcome);

        _clock.Advance(registration.EmailConfirmation.ExpiresAt - _clock.GetUtcNow());
        Assert.Equal(2, await database.EmailConfirmationSessions.CountAsync(Cancellation));
        await CheckSessionAsync(first, "InvalidSession");
        await CheckSessionAsync(second, "InvalidSession", resend: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupPreservesBothHourlyLimitsAndResetRequestsStayGeneric(bool leased)
    {
        await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IOptions<PasswordResetOptions>>().Value.UseDeliveryLeases = leased;
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var registration = await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new(Email, "player", Password), Cancellation);
        string token = registration.EmailConfirmation!.SessionToken!;
        const string resetEmail = "eligible@example.test";
        PlatformUser eligible = new()
        {
            Email = resetEmail, NormalizedEmail = resetEmail.ToUpperInvariant(), EmailConfirmed = true, SecurityStamp = "test-stamp"
        };
        database.Users.Add(eligible);
        DateTimeOffset now = _clock.GetUtcNow();
        for (int i = 0; i < 5; i++)
        {
            DateTimeOffset created = now.AddMinutes(-58 + i * 10);
            if (i < 4)
            {
                database.EmailConfirmationDeliveries.Add(new()
                {
                    UserId = registration.UserId!.Value, Status = "Uncertain", CreatedAt = created, ProcessedAt = created
                });
            }
            database.PasswordResetEmailDeliveries.Add(new()
            {
                UserId = eligible.Id, SecurityStamp = eligible.SecurityStamp, CreatedAt = created,
                Status = "Uncertain", ProcessedAt = created, OutcomeReason = EmailDeliveryReason.TransportInterrupted
            });
        }
        await database.SaveChangesAsync(Cancellation);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>().RunBatchAsync(Cancellation);
        await CheckSessionAsync(token, "RateLimited", "Queued", now.AddMinutes(2), resend: true);
        await RequestResetAsync("unknown@example.test");
        await RequestResetAsync(Email);
        await RequestResetAsync(resetEmail);
        Assert.Equal(5, await database.PasswordResetEmailDeliveries.CountAsync(Cancellation));

        _clock.Advance(TimeSpan.FromMinutes(1));
        await CheckSessionAsync(token, "Queued", "Queued", now.AddMinutes(12), resend: true);
        await RequestResetAsync(resetEmail);
        await RequestResetAsync(resetEmail);
        Assert.Equal(6, await database.PasswordResetEmailDeliveries.CountAsync(Cancellation));
        Assert.True(await database.PasswordResetEmailDeliveries.AnyAsync(d => d.UserId == eligible.Id && d.Status == "Queued", Cancellation));
    }

    private async Task RequestResetAsync(string email)
    {
        using var response = await _client.PostAsJsonAsync("/api/identity/password-reset/request", new { email }, Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Cancellation));
    }

    private async Task CheckSessionAsync(string token, string code, string? status = null,
        DateTimeOffset? deadline = null, bool resend = false)
    {
        using var request = new HttpRequestMessage(resend ? HttpMethod.Post : HttpMethod.Get,
            resend ? StatusUrl + "/resend" : StatusUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request, Cancellation);
        Assert.Equal(code switch
        {
            "InvalidSession" => HttpStatusCode.Unauthorized,
            "RateLimited" => HttpStatusCode.TooManyRequests,
            _ => HttpStatusCode.OK
        }, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(["code", "emailConfirmation"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(code, body.GetProperty("code").GetString());
        JsonElement metadata = body.GetProperty("emailConfirmation");
        if (status is null)
        {
            Assert.Equal(JsonValueKind.Null, metadata.ValueKind);
            return;
        }
        AssertMetadata(metadata, status, deadline);
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("sessionToken").ValueKind);
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("userId").ValueKind);
    }

    private static void AssertMetadata(JsonElement metadata, string status, DateTimeOffset? deadline)
    {
        Assert.Equal(["deliveryStatus", "expiresAt", "failureCode", "resendAvailableAt", "serverNow", "sessionToken", "userId"],
            metadata.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(status, metadata.GetProperty("deliveryStatus").GetString());
        Assert.Equal(deadline, metadata.GetProperty("resendAvailableAt").Deserialize<DateTimeOffset?>());
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("failureCode").ValueKind);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}
