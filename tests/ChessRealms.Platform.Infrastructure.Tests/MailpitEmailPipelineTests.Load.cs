using System.Data.Common;
using System.Diagnostics;

using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed partial class MailpitEmailPipelineTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MeasureEmailBacklogWithMailpit(int concurrency)
    {
        await InitializeHostAsync();
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await SeedBacklogAsync(db, 2, 1);
        await DrainAsync(new LoadMetrics());
        var metrics = new LoadMetrics();
        await SeedBacklogAsync(db, 40, 20);
        DateTimeOffset queued = await DrainAsync(metrics);

        var confirmations = await db.EmailConfirmationDeliveryAttempts.OrderBy(a => a.StartedAt).Skip(2).ToArrayAsync(Cancellation);
        var resets = await db.PasswordResetEmailDeliveryAttempts.OrderBy(a => a.StartedAt).Skip(1).ToArrayAsync(Cancellation);
        EmailDeliveryAttempt[] attempts = [.. confirmations, .. resets];
        Assert.Equal(60, attempts.Length);
        Assert.All(attempts, a => Assert.Equal(EmailAcceptance.Accepted, a.Outcome));
        Assert.Equal(60, metrics.Sends);
        Assert.Equal(0, metrics.Open);
        Assert.True(metrics.Peak > 0);

        DateTimeOffset start = attempts.Min(a => a.StartedAt);
        double seconds = (attempts.Max(a => a.FinishedAt!.Value) - start).TotalSeconds;
        int expired = attempts.Count(a => a.Reason == EmailDeliveryReason.LeaseExpired);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{concurrency}+1: max queue age (confirmation/reset) {(confirmations[^1].StartedAt - queued).TotalSeconds:F2}s/" +
            $"{(resets[^1].StartedAt - queued).TotalSeconds:F2}s, {attempts.Length / seconds:F2} sends/s, " +
            $"mean SMTP {metrics.MeanSmtpMs:F2}ms, peak DB {metrics.Peak}, expired leases {expired}");

        async Task<DateTimeOffset> DrainAsync(LoadMetrics sample)
        {
            using var worker = CreateHost(services =>
            {
                services.Configure<IdentityEmailQueueOptions<ConfirmationEmailDispatcher>>(o => o.Concurrency = concurrency);
                services.AddDbContext<IdentityDbContext>(o => o.AddInterceptors(sample));
                services.AddSingleton(sample);
                services.AddSingleton<IConfirmationEmailSender, TimedSender>();
                services.AddSingleton<IPasswordResetEmailSender, TimedSender>();
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            CancellationToken token = timeout.Token;
            DateTimeOffset released = await db.Database.SqlQueryRaw<DateTimeOffset>(
                """SELECT clock_timestamp() AS "Value" """).SingleAsync(token);
            await db.EmailConfirmationDeliveries.Where(d => d.Status == "Queued")
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.CreatedAt, released), token);
            await db.PasswordResetEmailDeliveries.Where(d => d.Status == "Queued")
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.CreatedAt, released), token);
            await worker.StartAsync(token);
            try
            {
                while (await db.EmailConfirmationDeliveries.AnyAsync(d => d.Status != "Sent", token)
                    || await db.PasswordResetEmailDeliveries.AnyAsync(d => d.Status != "Sent", token))
                {
                    await Task.Delay(50, token);
                }
            }
            finally
            {
                await worker.StopAsync(Cancellation);
            }
            return released;
        }
    }

    // Count logical checkouts on the worker host only. The observer uses a separate host.
    private sealed class LoadMetrics : DbConnectionInterceptor
    {
        private readonly Lock _connections = new();
        private long _smtpTicks;
        private int _sends;
        public int Sends => _sends;
        public double MeanSmtpMs => TimeSpan.FromTicks(_smtpTicks).TotalMilliseconds / Sends;
        public int Open { get; private set; }
        public int Peak { get; private set; }

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            lock (_connections)
            {
                Peak = Math.Max(Peak, ++Open);
            }
            return Task.CompletedTask;
        }

        public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
        {
            lock (_connections)
            {
                Open--;
            }
            return Task.CompletedTask;
        }

        public async Task<EmailSendResult> MeasureAsync(Func<Task<EmailSendResult>> submit, CancellationToken token)
        {
            // Model provider latency separately from the measured Mailpit round trip.
            await Task.Delay(100, token);
            long start = Stopwatch.GetTimestamp();
            var result = await submit();
            Interlocked.Add(ref _smtpTicks, Stopwatch.GetElapsedTime(start).Ticks);
            Interlocked.Increment(ref _sends);
            return result;
        }
    }

    private sealed class TimedSender(SmtpConfirmationEmailSender smtp, LoadMetrics metrics)
        : IConfirmationEmailSender, IPasswordResetEmailSender
    {
        public Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken) =>
            metrics.MeasureAsync(() => smtp.SendAsync(email, cancellationToken), cancellationToken);

        public Task<EmailSendResult> SendPasswordResetAsync(string recipient, string link, CancellationToken cancellationToken) =>
            metrics.MeasureAsync(() => ((IPasswordResetEmailSender)smtp)
                .SendPasswordResetAsync(recipient, link, cancellationToken), cancellationToken);
    }
}
