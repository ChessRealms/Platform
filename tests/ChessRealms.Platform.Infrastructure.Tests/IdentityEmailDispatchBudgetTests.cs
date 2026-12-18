using System.Threading.Channels;

using ChessRealms.Platform.Infrastructure.Identity;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class IdentityEmailDispatchBudgetTests
{
    private readonly DispatchClock _clock = new();
    private readonly Channel<ControlledDispatcher> _claims = Channel.CreateUnbounded<ControlledDispatcher>();

    [Fact]
    public async Task AttemptTimeoutAllowsASeparateBoundedWriteBeforeTheNextClaim()
    {
        using var deadline = TestDeadline();
        using IHost host = CreateHost();
        await host.StartAsync(deadline.Token);
        ControlledDispatcher first = await _claims.Reader.ReadAsync(deadline.Token);
        _clock.Expire(TimeSpan.FromSeconds(30));
        CancellationToken write = await first.Finalizing.Task.WaitAsync(deadline.Token);
        Assert.True(first.Budget.AttemptToken.IsCancellationRequested);
        Assert.False(write.IsCancellationRequested);
        Assert.Equal(write, first.Budget.GetFinalizationToken(first.LeaseUntil));
        Assert.False(_claims.Reader.TryPeek(out _));

        _clock.Expire(TimeSpan.FromSeconds(5));
        await first.Disposed.Task.WaitAsync(deadline.Token);
        Assert.True(write.IsCancellationRequested);
        Assert.False(first.Saved);
        await _clock.Polling.Task.WaitAsync(deadline.Token);
        _clock.Expire(TimeSpan.FromSeconds(2));
        ControlledDispatcher next = await _claims.Reader.ReadAsync(deadline.Token);
        Assert.NotSame(first, next);
        Assert.False(next.Budget.AttemptToken.IsCancellationRequested);
        _clock.Expire(TimeSpan.FromSeconds(30));
        CancellationToken retryWrite = await next.Finalizing.Task.WaitAsync(deadline.Token);
        Assert.False(retryWrite.IsCancellationRequested);
        next.AllowWrite.SetResult();
        await next.Disposed.Task.WaitAsync(deadline.Token);
        Assert.True(next.Saved);

        // A successful write allows an immediate poll with a fresh attempt.
        ControlledDispatcher last = await _claims.Reader.ReadAsync(deadline.Token);
        last.AllowWrite.SetResult();
        await host.StopAsync(deadline.Token);
    }

    [Fact]
    public async Task ShutdownStopsClaimsAndLetsAnAvailableResultCommit()
    {
        using var deadline = TestDeadline();
        using IHost host = CreateHost();
        await host.StartAsync(deadline.Token);
        ControlledDispatcher claim = await _claims.Reader.ReadAsync(deadline.Token);
        // Another hosted service may still be stopping before this worker gets StopAsync.
        host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        CancellationToken write = await claim.Finalizing.Task.WaitAsync(deadline.Token);
        Assert.True(claim.Budget.AttemptToken.IsCancellationRequested);
        Assert.False(write.IsCancellationRequested);
        claim.AllowWrite.SetResult();
        await claim.Disposed.Task.WaitAsync(deadline.Token);
        Assert.True(claim.Saved);
        await host.StopAsync(deadline.Token);
        Assert.False(_claims.Reader.TryPeek(out _));
    }

    [Fact]
    public async Task ShutdownWaitsOnlyForTheRemainingLeaseWhenTheWriteStalls()
    {
        using var deadline = TestDeadline();
        using IHost host = CreateHost();
        await host.StartAsync(deadline.Token);
        ControlledDispatcher claim = await _claims.Reader.ReadAsync(deadline.Token);
        _clock.Now = claim.LeaseUntil.AddSeconds(-1);
        Task stopping = host.StopAsync(deadline.Token);
        CancellationToken write = await claim.Finalizing.Task.WaitAsync(deadline.Token);
        Assert.False(write.IsCancellationRequested);
        Assert.False(stopping.IsCompleted);
        _clock.Expire(TimeSpan.FromSeconds(1));
        await stopping;
        Assert.True(write.IsCancellationRequested);
        Assert.False(claim.Saved);
        Assert.True(claim.Disposed.Task.IsCompletedSuccessfully);
        Assert.False(_claims.Reader.TryPeek(out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ExpiredLeaseCannotStartANewWrite(int ticksRemaining)
    {
        using var budget = new IdentityEmailDispatchBudget(new CancellationToken(true), new(), _clock);
        CancellationToken write = budget.GetFinalizationToken(_clock.Now.AddTicks(ticksRemaining));
        Assert.True(write.IsCancellationRequested);
        Assert.Equal(write, budget.GetFinalizationToken(_clock.Now.AddMinutes(1)));
    }

    private IHost CreateHost()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddScoped(_ => new ControlledDispatcher(_clock, _claims.Writer));
        builder.Services.AddHostedService<IdentityEmailWorker<ControlledDispatcher>>();
        return builder.Build();
    }

    private static CancellationTokenSource TestDeadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        return deadline;
    }

    private sealed class ControlledDispatcher(TimeProvider clock, ChannelWriter<ControlledDispatcher> claims)
        : IIdentityEmailDispatcher, IDisposable
    {
        public IdentityEmailDispatchBudget Budget { get; private set; } = null!;
        public DateTimeOffset LeaseUntil { get; private set; }
        public TaskCompletionSource<CancellationToken> Finalizing { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Saved { get; private set; }

        public async Task<bool> DispatchNextAsync(IdentityEmailDispatchBudget budget)
        {
            Budget = budget;
            LeaseUntil = clock.GetUtcNow() + budget.LeaseDuration;
            claims.TryWrite(this);
            // Model a provider returning a known outcome in response to cancellation.
            await Task.Delay(Timeout.InfiniteTimeSpan, budget.AttemptToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            CancellationToken write = budget.GetFinalizationToken(LeaseUntil);
            Finalizing.SetResult(write);
            await AllowWrite.Task.WaitAsync(write);
            Saved = true;
            return true;
        }

        public void Dispose() => Disposed.SetResult();
    }

    private sealed class DispatchClock : TimeProvider
    {
        private readonly Dictionary<TimeSpan, ITimer> _timers = [];
        public TaskCompletionSource Polling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            _timers[dueTime] = timer;
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                Polling.TrySetResult();
            }
            return timer;
        }

        public void Expire(TimeSpan delay)
        {
            Now += delay;
            Assert.True(_timers[delay].Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        }
    }
}
