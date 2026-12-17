using System.Threading.Channels;

using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class IdentityEmailWorkerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
    private readonly IContainer _mailpit = new ContainerBuilder(ContainerImages.Mailpit)
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
            request.ForPort(8025).ForPath("/api/v1/messages")))
        .Build();
    private readonly DeliveryGate _gate = new();
    private readonly DispatchClock _clock = new();
    private IHost _host = null!;
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(Cancellation), _mailpit.StartAsync(Cancellation));
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = _postgres.GetConnectionString(),
            ["Identity:EmailDelivery:AttemptTimeout"] = "00:00:28",
            ["Identity:EmailDelivery:PollDelay"] = "00:01:00",
            ["Identity:PasswordReset:ResetUrl"] = "https://localhost:7011/reset-password",
            ["Identity:EmailConfirmation:Smtp:Host"] = _mailpit.Hostname,
            ["Identity:EmailConfirmation:Smtp:Port"] = _mailpit.GetMappedPublicPort(1025).ToString(),
            ["Identity:EmailConfirmation:Smtp:Security"] = "None",
            ["Identity:EmailConfirmation:Smtp:FromAddress"] = "no-reply@example.test"
        });
        builder.AddInfrastructure();
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddDbContext<IdentityDbContext>(options => options.AddInterceptors(_gate));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddIdentityEmailWorkers();
        _host = builder.Build();

        await using var scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await database.Database.MigrateAsync(Cancellation);
        PlatformUser first = new() { Email = "confirmation@example.test", SecurityStamp = "first" };
        PlatformUser second = new() { Email = "reset@example.test", EmailConfirmed = true, SecurityStamp = "second" };
        database.Users.AddRange(first, second);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        database.EmailConfirmationDeliveries.Add(new() { UserId = first.Id, CreatedAt = now });
        database.PasswordResetEmailDeliveries.Add(new() { UserId = second.Id, CreatedAt = now, SecurityStamp = second.SecurityStamp });
        await database.SaveChangesAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            if (!_host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.IsCancellationRequested)
            {
                await _host.StopAsync(Cancellation);
            }
            _host.Dispose();
        }
        await _mailpit.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task OfflineSmtpStillFailsBothQueuesWithoutAutomaticRecovery()
    {
        await _mailpit.StopAsync(Cancellation);
        using var deadline = TestDeadline();
        await _host.StartAsync(deadline.Token);
        await _clock.WaitForPollAsync(deadline.Token);
        await _clock.WaitForPollAsync(deadline.Token);
        await AssertStatusesAsync("Failed", "Failed");
    }

    [Fact]
    public async Task SlowConfirmationLeavesResetItsFullBudget()
    {
        using var deadline = TestDeadline();
        await _host.StartAsync(deadline.Token);
        Attempt confirmation = await _gate.Confirmations.ReadAsync(deadline.Token);
        Attempt reset = await _gate.Resets.ReadAsync(deadline.Token);
        Assert.NotSame(confirmation.Context, reset.Context);
        Assert.NotEqual(confirmation.Token, reset.Token);

        _clock.Advance(TimeSpan.FromSeconds(5));
        reset.Complete();
        await _clock.WaitForPollAsync(deadline.Token);
        await AssertStatusesAsync("Queued", "Sent");
        reset.AssertDisposed();

        _clock.Advance(TimeSpan.FromSeconds(22));
        confirmation.Complete();
        await _clock.WaitForPollAsync(deadline.Token);
        await AssertStatusesAsync("Sent", "Sent");
        confirmation.AssertDisposed();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StalledDispatchTimesOutIndependentlyAndCanResume(bool stallConfirmation)
    {
        using var deadline = TestDeadline();
        await _host.StartAsync(deadline.Token);
        var stalledQueue = stallConfirmation ? _gate.Confirmations : _gate.Resets;
        var otherQueue = stallConfirmation ? _gate.Resets : _gate.Confirmations;
        Attempt stalled = await stalledQueue.ReadAsync(deadline.Token);
        Attempt other = await otherQueue.ReadAsync(deadline.Token);
        other.Complete();
        await _clock.WaitForPollAsync(deadline.Token);
        Assert.False(stalled.Token.IsCancellationRequested);

        _clock.Advance(TimeSpan.FromSeconds(28));
        await _clock.WaitForPollAsync(deadline.Token);
        Assert.True(stalled.Token.IsCancellationRequested);
        stalled.AssertDisposed();
        await AssertStatusesAsync(stallConfirmation ? "Queued" : "Sent", stallConfirmation ? "Sent" : "Queued");

        _clock.Advance(TimeSpan.FromMinutes(1));
        Attempt resumed = await stalledQueue.ReadAsync(deadline.Token);
        Assert.NotEqual(stalled.ContextId, resumed.ContextId);
        Assert.NotEqual(stalled.Token, resumed.Token);
        resumed.Complete();
        await _clock.WaitForPollAsync(deadline.Token);
        await _clock.WaitForPollAsync(deadline.Token);
        await AssertStatusesAsync("Sent", "Sent");
    }

    [Fact]
    public async Task FailedDispatchWaitsBeforePollingAndShutdownRollsBackItsNextAttempt()
    {
        using var deadline = TestDeadline();
        await _host.StartAsync(deadline.Token);
        Attempt failed = await _gate.Confirmations.ReadAsync(deadline.Token);
        failed.Fail();
        Attempt reset = await _gate.Resets.ReadAsync(deadline.Token);
        reset.Complete();
        await _clock.WaitForPollAsync(deadline.Token);
        await _clock.WaitForPollAsync(deadline.Token);
        failed.AssertDisposed();
        await AssertStatusesAsync("Queued", "Sent");

        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(_gate.Confirmations.TryPeek(out _));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Attempt pending = await _gate.Confirmations.ReadAsync(deadline.Token);
        await _host.StopAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        Assert.True(pending.Token.IsCancellationRequested);
        pending.AssertDisposed();
        await AssertStatusesAsync("Queued", "Sent");
    }

    private CancellationTokenSource TestDeadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private async Task AssertStatusesAsync(string confirmation, string reset)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(confirmation, await database.EmailConfirmationDeliveries.Select(d => d.Status).SingleAsync(Cancellation));
        Assert.Equal(reset, await database.PasswordResetEmailDeliveries.Select(d => d.Status).SingleAsync(Cancellation));
    }

    private sealed record Attempt(DbContext Context, CancellationToken Token)
    {
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DbContextId ContextId { get; } = Context.ContextId;

        public Task WaitAsync() => _resume.Task.WaitAsync(Token);
        public void Complete() => _resume.SetResult();
        public void Fail() => _resume.SetException(new InvalidOperationException("Simulated write failure."));
        public void AssertDisposed() => Assert.Throws<ObjectDisposedException>(() => Context.Entry(new PlatformUser()));
    }

    // Pause the final write after real SMTP acceptance, while the dispatch token still owns the transaction.
    private sealed class DeliveryGate : SaveChangesInterceptor
    {
        private readonly Channel<Attempt> _confirmations = Channel.CreateUnbounded<Attempt>();
        private readonly Channel<Attempt> _resets = Channel.CreateUnbounded<Attempt>();
        public ChannelReader<Attempt> Confirmations => _confirmations.Reader;
        public ChannelReader<Attempt> Resets => _resets.Reader;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var tracker = eventData.Context!.ChangeTracker;
            ChannelWriter<Attempt>? writer = null;
            if (tracker.Entries<ConfirmationEmailDelivery>()
                .Any(d => d.State == EntityState.Modified && d.Entity.Status == "Sent"))
            {
                writer = _confirmations.Writer;
            }
            else if (tracker.Entries<PasswordResetEmailDelivery>()
                .Any(d => d.State == EntityState.Modified && d.Entity.Status == "Sent"))
            {
                writer = _resets.Writer;
            }
            if (writer is not null)
            {
                var attempt = new Attempt(eventData.Context, cancellationToken);
                writer.TryWrite(attempt);
                await attempt.WaitAsync();
            }
            return result;
        }
    }

    private sealed class DispatchClock : TimeProvider
    {
        private readonly Channel<bool> _polls = Channel.CreateUnbounded<bool>();
        private readonly List<(TimeSpan Due, ITimer Timer)> _timers = [];
        private TimeSpan _elapsed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            // Only control the two dispatch timers. Leave cleanup and the test deadline alone.
            if (dueTime != TimeSpan.FromSeconds(28) && dueTime != TimeSpan.FromMinutes(1))
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }
            ITimer timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            lock (_timers)
            {
                _timers.Add((_elapsed + dueTime, timer));
            }
            if (dueTime == TimeSpan.FromMinutes(1))
            {
                _polls.Writer.TryWrite(true);
            }
            return timer;
        }

        public ValueTask<bool> WaitForPollAsync(CancellationToken token) => _polls.Reader.ReadAsync(token);

        public void Advance(TimeSpan duration)
        {
            lock (_timers)
            {
                _elapsed += duration;
                foreach (var item in _timers.Where(timer => timer.Due <= _elapsed))
                {
                    item.Timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                }
                _timers.RemoveAll(item => item.Due <= _elapsed);
            }
        }
    }
}
