using System.Threading.Channels;

using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed partial class MailpitEmailPipelineTests
{
    [Fact]
    public async Task ReplicasBoundEachQueueAndRefillFreeSlotsUntilShutdown()
    {
        var first = new SendGate();
        var second = new SendGate();
        await InitializeHostAsync(first.Register);
        using var peer = CreateHost(services =>
        {
            second.Register(services);
            services.Configure<IdentityEmailQueueOptions<ConfirmationEmailDispatcher>>(o => o.Concurrency = 1);
            services.Configure<IdentityEmailQueueOptions<PasswordResetEmailDispatcher>>(o => o.Concurrency = 2);
        });
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await SeedBacklogAsync(db, 6, 6);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        try
        {
            await Task.WhenAll(_host.StartAsync(token), peer.StartAsync(token));
            var slow = await first.Confirmations.Reader.ReadAsync(token);
            var failed = await first.Confirmations.Reader.ReadAsync(token);
            var reset = await first.Resets.Reader.ReadAsync(token);
            var confirmation = await second.Confirmations.Reader.ReadAsync(token);
            var slowReset = await second.Resets.Reader.ReadAsync(token);
            var sent = await second.Resets.Reader.ReadAsync(token);
            PendingSend[] initial = [slow, failed, reset, confirmation, slowReset, sent];
            Assert.Equal(6, initial.Select(s => s.Context).Distinct().Count());
            Assert.Equal(6, initial.Select(s => s.Token).Distinct().Count());

            failed.Result.SetException(new InvalidOperationException("Simulated provider failure"));
            sent.Result.SetResult(EmailSendResult.Accepted);
            var next = await first.Confirmations.Reader.ReadAsync(token);
            var nextReset = await second.Resets.Reader.ReadAsync(token);
            // A pooled context can return for another scope with a new lease ID.
            Assert.NotEqual(failed.ContextId, next.ContextId);
            Assert.NotEqual(sent.ContextId, nextReset.ContextId);
            PendingSend[] remaining = [slow, reset, confirmation, slowReset, next, nextReset];
            Assert.Equal(6, remaining.Select(s => s.Context).Distinct().Count());
            Assert.DoesNotContain(next.Token, initial.Select(s => s.Token));
            Assert.DoesNotContain(nextReset.Token, initial.Select(s => s.Token));
            Assert.False(slow.Token.IsCancellationRequested);
            Assert.False(slowReset.Token.IsCancellationRequested);
            Assert.Equal(3, await db.EmailConfirmationDeliveries.CountAsync(d => d.Status == "Processing", token));
            Assert.Equal(3, await db.PasswordResetEmailDeliveries.CountAsync(d => d.Status == "Processing", token));

            await Task.WhenAll(_host.StopAsync(token), peer.StopAsync(token));
            foreach (PendingSend active in remaining)
            {
                Assert.True(active.Token.IsCancellationRequested);
                Assert.Throws<ObjectDisposedException>(() => active.Context.Entry(new PlatformUser()));
            }
            foreach (var gate in new[] { first, second })
            {
                Assert.False(gate.Confirmations.Reader.TryPeek(out _));
                Assert.False(gate.Resets.Reader.TryPeek(out _));
            }
            Assert.Equal(4, await db.EmailConfirmationDeliveryAttempts.CountAsync(token));
            Assert.Equal(4, await db.PasswordResetEmailDeliveryAttempts.CountAsync(token));
            Assert.Equal(1, await db.EmailConfirmationDeliveries.CountAsync(d => d.Status == "Failed", token));
            Assert.Equal(1, await db.PasswordResetEmailDeliveries.CountAsync(d => d.Status == "Sent", token));
            Assert.Equal(5, await db.EmailConfirmationDeliveries.CountAsync(d => d.Status == "Queued", token));
            Assert.Equal(5, await db.PasswordResetEmailDeliveries.CountAsync(d => d.Status == "Queued", token));
        }
        finally
        {
            if (!peer.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.IsCancellationRequested)
            {
                await peer.StopAsync(Cancellation);
            }
        }
    }

    [Fact]
    public async Task OlderSendsFinishingLastPreserveTheReplacementResults()
    {
        var gate = new SendGate();
        await InitializeHostAsync(services =>
        {
            gate.Register(services);
            services.Configure<IdentityEmailQueueOptions<PasswordResetEmailDispatcher>>(o => o.Concurrency = 2);
            services.Configure<IdentityEmailDispatchOptions>(o => o.PollDelay = TimeSpan.FromMilliseconds(50));
        });
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        string session = await EnqueueBothAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE identity."EmailConfirmationDeliveries" SET "CreatedAt" = clock_timestamp() - interval '2 minutes';
            UPDATE identity."PasswordResetEmailDeliveries" SET "CreatedAt" = clock_timestamp() - interval '2 minutes';
            """, Cancellation);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        await _host.StartAsync(token);
        var original = await gate.Confirmations.Reader.ReadAsync(token);
        var reset = await gate.Resets.Reader.ReadAsync(token);
        Assert.Equal("Queued", (await ResendAsync(session)).Code);
        await RequestResetAsync(ResetAddress);
        var newer = await gate.Confirmations.Reader.ReadAsync(token);
        var newerReset = await gate.Resets.Reader.ReadAsync(token);
        var refusal = EmailSendResult.NotAccepted(EmailSendFailure.PermanentRejection);
        newer.Result.SetResult(refusal);
        newerReset.Result.SetResult(refusal);
        await WaitForBothAsync(db, "Failed", 2);
        original.Result.SetResult(EmailSendResult.Accepted);
        reset.Result.SetResult(EmailSendResult.Accepted);
        await WaitForBothAsync(db, "Sent", 2);
        Assert.Equal("Failed", (await StatusAsync(session)).EmailConfirmation!.DeliveryStatus);
        AssertOrder(await db.EmailConfirmationDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ToArrayAsync(token));
        AssertOrder(await db.PasswordResetEmailDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ToArrayAsync(token));

        static void AssertOrder(EmailDelivery[] deliveries)
        {
            Assert.Equal(deliveries[1].Id, deliveries[0].SupersededByDeliveryId);
            Assert.Equal("Sent", deliveries[0].Status);
            Assert.Equal("Failed", deliveries[1].Status);
            Assert.All(deliveries, d => Assert.Equal(1, d.AttemptCount));
        }
    }

    private async Task SeedBacklogAsync(IdentityDbContext db, int confirmations, int resets)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string batch = Guid.NewGuid().ToString("N");
        for (int i = 0; i < confirmations + resets; i++)
        {
            var user = new PlatformUser
            {
                Email = $"load-{batch}-{i}@example.test", EmailConfirmed = i >= confirmations, SecurityStamp = "test"
            };
            db.Users.Add(user);
            if (user.EmailConfirmed)
            {
                db.PasswordResetEmailDeliveries.Add(new() { UserId = user.Id, CreatedAt = now, SecurityStamp = user.SecurityStamp });
            }
            else
            {
                db.EmailConfirmationDeliveries.Add(new() { UserId = user.Id, CreatedAt = now });
            }
        }
        await db.SaveChangesAsync(Cancellation);
    }

    private sealed record PendingSend(IdentityDbContext Context, CancellationToken Token)
    {
        public DbContextId ContextId { get; } = Context.ContextId;
        public TaskCompletionSource<EmailSendResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class SendGate
    {
        public Channel<PendingSend> Confirmations { get; } = Channel.CreateUnbounded<PendingSend>();
        public Channel<PendingSend> Resets { get; } = Channel.CreateUnbounded<PendingSend>();

        public void Register(IServiceCollection services)
        {
            services.AddSingleton(this);
            services.AddScoped<IConfirmationEmailSender, GatedSender>();
            services.AddScoped<IPasswordResetEmailSender, GatedSender>();
        }
    }

    private sealed class GatedSender(SendGate gate, IdentityDbContext db) : IConfirmationEmailSender, IPasswordResetEmailSender
    {
        public Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken) =>
            PauseAsync(gate.Confirmations, cancellationToken);

        public Task<EmailSendResult> SendPasswordResetAsync(string recipient, string link, CancellationToken cancellationToken) =>
            PauseAsync(gate.Resets, cancellationToken);

        private Task<EmailSendResult> PauseAsync(Channel<PendingSend> channel, CancellationToken token)
        {
            var send = new PendingSend(db, token);
            channel.Writer.TryWrite(send);
            return send.Result.Task.WaitAsync(token);
        }
    }
}
