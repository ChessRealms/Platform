using System.Threading.Channels;

using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class IdentityEmailCleanupTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
    private readonly CleanupClock _clock = new();
    private readonly BlockedSender _sender = new();
    private IHost _host = null!;
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync(Cancellation);
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = _postgres.GetConnectionString(),
            ["Identity:EmailDelivery:Cleanup:Interval"] = "00:20:00",
            ["Identity:EmailDelivery:Cleanup:BatchSize"] = "2"
        });
        builder.AddInfrastructure();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton<IConfirmationEmailSender>(_sender);
        builder.Services.AddIdentityEmailWorkers();
        _host = builder.Build();
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.MigrateAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        _host?.Dispose();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task CleanupPreservesActiveWorkAndBothSidesOfTheRetentionBoundary()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var cleanup = scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>();
        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset cutoff = now.AddDays(-7);
        PlatformUser user = new();
        database.Users.Add(user);
        database.EmailConfirmationSessions.AddRange(
            new() { UserId = user.Id, TokenHash = "expired", ExpiresAt = now },
            new() { UserId = user.Id, TokenHash = "valid", ExpiresAt = now.AddSeconds(1) });
        foreach (string status in new[] { "Sent", "Failed", "Cancelled", "Queued", "Processing", "Future" })
        {
            AddDeliveries(database, user.Id, status, cutoff.AddSeconds(-1));
        }
        AddDeliveries(database, user.Id, "Sent", cutoff);
        AddDeliveries(database, user.Id, "Failed", cutoff.AddSeconds(1));
        AddDeliveries(database, user.Id, "Failed", now.AddMinutes(-1));
        await database.SaveChangesAsync(Cancellation);

        Assert.True(await cleanup.RunBatchAsync(Cancellation));
        Assert.Equal(7, await database.EmailConfirmationDeliveries.CountAsync(Cancellation));
        Assert.Equal(7, await database.PasswordResetEmailDeliveries.CountAsync(Cancellation));
        Assert.False(await cleanup.RunBatchAsync(Cancellation));
        Assert.Equal("valid", await database.EmailConfirmationSessions.Select(s => s.TokenHash).SingleAsync(Cancellation));
        var expected = new[]
        {
            new { Status = "Future", CreatedAt = cutoff.AddSeconds(-1) },
            new { Status = "Processing", CreatedAt = cutoff.AddSeconds(-1) },
            new { Status = "Queued", CreatedAt = cutoff.AddSeconds(-1) },
            new { Status = "Sent", CreatedAt = cutoff },
            new { Status = "Failed", CreatedAt = cutoff.AddSeconds(1) },
            new { Status = "Failed", CreatedAt = now.AddMinutes(-1) }
        };
        Assert.Equal(expected, await database.EmailConfirmationDeliveries.OrderBy(d => d.CreatedAt).ThenBy(d => d.Status)
            .Select(d => new { d.Status, d.CreatedAt }).ToArrayAsync(Cancellation));
        Assert.Equal(expected, await database.PasswordResetEmailDeliveries.OrderBy(d => d.CreatedAt).ThenBy(d => d.Status)
            .Select(d => new { d.Status, d.CreatedAt }).ToArrayAsync(Cancellation));
    }

    [Fact]
    public async Task CleanupUsesCompletionTimeAndKeepsLeasesAndTheirAttempts()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var cleanup = scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>();
        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset cutoff = now.AddDays(-7);
        PlatformUser user = new();
        database.Users.Add(user);

        Guid Seed(string status, DateTimeOffset? processedAt = null, DateTimeOffset? leaseUntil = null)
        {
            Guid id = Guid.NewGuid();
            DateTimeOffset createdAt = cutoff.AddDays(-1);
            database.EmailConfirmationDeliveries.Add(new()
            {
                Id = id, UserId = user.Id, CreatedAt = createdAt, Status = status,
                AttemptCount = 1, ProcessedAt = processedAt, LeaseUntil = leaseUntil
            });
            database.PasswordResetEmailDeliveries.Add(new()
            {
                Id = id, UserId = user.Id, CreatedAt = createdAt, Status = status, SecurityStamp = "test-stamp",
                AttemptCount = 1, ProcessedAt = processedAt, LeaseUntil = leaseUntil
            });
            EmailAcceptance? outcome = processedAt is null ? null : EmailAcceptance.Unknown;
            database.EmailConfirmationDeliveryAttempts.Add(new()
            {
                DeliveryId = id, AttemptNumber = 1, StartedAt = createdAt, FinishedAt = processedAt, Outcome = outcome
            });
            database.PasswordResetEmailDeliveryAttempts.Add(new()
            {
                DeliveryId = id, AttemptNumber = 1, StartedAt = createdAt, FinishedAt = processedAt, Outcome = outcome
            });
            return id;
        }

        Seed("Uncertain", cutoff.AddSeconds(-1));
        Guid[] retained =
        [
            Seed("Uncertain", cutoff),
            Seed("Uncertain", cutoff.AddSeconds(1)),
            Seed("Processing", leaseUntil: now.AddMinutes(-1)),
            Seed("Processing", leaseUntil: now.AddMinutes(1))
        ];
        await database.SaveChangesAsync(Cancellation);

        Assert.False(await cleanup.RunBatchAsync(Cancellation));
        Assert.False(await cleanup.RunBatchAsync(Cancellation));
        Assert.Equivalent(retained, await database.EmailConfirmationDeliveries.Select(d => d.Id).ToArrayAsync(Cancellation), strict: true);
        Assert.Equivalent(retained, await database.PasswordResetEmailDeliveries.Select(d => d.Id).ToArrayAsync(Cancellation), strict: true);
        Assert.Equivalent(retained, await database.EmailConfirmationDeliveryAttempts.Select(a => a.DeliveryId).ToArrayAsync(Cancellation), strict: true);
        Assert.Equivalent(retained, await database.PasswordResetEmailDeliveryAttempts.Select(a => a.DeliveryId).ToArrayAsync(Cancellation), strict: true);
    }

    [Fact]
    public async Task AnotherReplicaSkipsLockedRowsAndAnInterruptedBatchCanBeRepeated()
    {
        await using AsyncServiceScope first = _host.Services.CreateAsyncScope();
        await using AsyncServiceScope second = _host.Services.CreateAsyncScope();
        var database = first.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var other = second.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var cleanup = second.ServiceProvider.GetRequiredService<IdentityEmailCleanup>();
        PlatformUser user = new();
        database.Users.Add(user);
        for (int i = 0; i < 3; i++)
        {
            database.EmailConfirmationSessions.Add(new()
            {
                UserId = user.Id, TokenHash = $"expired-{i}", ExpiresAt = _clock.GetUtcNow()
            });
            AddDeliveries(database, user.Id, "Sent", _clock.GetUtcNow().AddDays(-8));
        }
        await database.SaveChangesAsync(Cancellation);

        await using var transaction = await database.Database.BeginTransactionAsync(Cancellation);
        Assert.True(await first.ServiceProvider.GetRequiredService<IdentityEmailCleanup>().RunBatchAsync(Cancellation));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        Assert.False(await cleanup.RunBatchAsync(deadline.Token));
        Assert.Equal(2, await other.EmailConfirmationSessions.CountAsync(Cancellation));
        Assert.Equal(2, await other.EmailConfirmationDeliveries.CountAsync(Cancellation));
        Assert.Equal(2, await other.PasswordResetEmailDeliveries.CountAsync(Cancellation));
        await transaction.RollbackAsync(Cancellation);

        Assert.True(await cleanup.RunBatchAsync(Cancellation));
        Assert.False(await cleanup.RunBatchAsync(Cancellation));
        Assert.False(await other.EmailConfirmationSessions.AnyAsync(Cancellation));
        Assert.False(await other.EmailConfirmationDeliveries.AnyAsync(Cancellation));
        Assert.False(await other.PasswordResetEmailDeliveries.AnyAsync(Cancellation));
    }

    [Fact]
    public async Task ScheduledCleanupProgressesDuringBlockedDispatchAndStopsWithTheHost()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var confirmation = scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
        RegistrationResult registration = await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new("player@example.test", "player", "Strong-password9!"), Cancellation);
        string token = registration.EmailConfirmation!.SessionToken!;
        Guid userId = registration.UserId!.Value;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await _host.StartAsync(deadline.Token);
        try
        {
            await _sender.Started.Task.WaitAsync(deadline.Token);
            await _clock.WaitForCleanupDelayAsync(deadline.Token);
            for (int i = 1; i <= 2; i++)
            {
                database.EmailConfirmationDeliveries.Add(new() { UserId = userId, CreatedAt = _clock.GetUtcNow() });
                AddDeliveries(database, userId, "Failed", _clock.GetUtcNow().AddDays(-8));
                await database.SaveChangesAsync(deadline.Token);
                _clock.AdvanceInterval();
                Assert.True(await database.EmailConfirmationSessions.AnyAsync(deadline.Token));
                string status = (await confirmation.GetStatusAsync(token, deadline.Token)).Code;
                Assert.Equal(i == 1 ? "EmailNotConfirmed" : "InvalidSession", status);
                _clock.ReleaseDelay();
                await _clock.WaitForCleanupDelayAsync(deadline.Token);
                Assert.False(await database.EmailConfirmationDeliveries.AnyAsync(d => d.Status == "Failed", deadline.Token));
                Assert.False(await database.PasswordResetEmailDeliveries.AnyAsync(deadline.Token));
                Assert.Equal(i == 1, await database.EmailConfirmationSessions.AnyAsync(deadline.Token));
            }
        }
        finally
        {
            await _host.StopAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        }
        Assert.Equal(3, await database.EmailConfirmationDeliveries.CountAsync(d => d.Status == "Queued", Cancellation));
    }

    private static void AddDeliveries(IdentityDbContext database, Guid userId, string status, DateTimeOffset createdAt)
    {
        DateTimeOffset? processedAt = status is "Sent" or "Failed" or "Cancelled" or "Uncertain" ? createdAt : null;
        database.EmailConfirmationDeliveries.Add(new()
        {
            UserId = userId, CreatedAt = createdAt, Status = status, ProcessedAt = processedAt
        });
        database.PasswordResetEmailDeliveries.Add(new()
        {
            UserId = userId, CreatedAt = createdAt, Status = status, ProcessedAt = processedAt, SecurityStamp = "test-stamp"
        });
    }

    private sealed class BlockedSender : IConfirmationEmailSender
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return EmailSendResult.Accepted;
        }
    }

    private sealed class CleanupClock : TimeProvider
    {
        private static readonly TimeSpan s_interval = TimeSpan.FromMinutes(20);
        private readonly Channel<ITimer> _delays = Channel.CreateUnbounded<ITimer>();
        private ITimer _delay = null!;
        private long _ticks = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).Ticks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != s_interval)
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }
            // Let the test check logical expiry before allowing the scheduled delete to run.
            ITimer timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            _delays.Writer.TryWrite(timer);
            return timer;
        }

        public async Task WaitForCleanupDelayAsync(CancellationToken cancellationToken) =>
            _delay = await _delays.Reader.ReadAsync(cancellationToken);

        public void AdvanceInterval() => Interlocked.Add(ref _ticks, s_interval.Ticks);

        public void ReleaseDelay() => _delay.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }
}
