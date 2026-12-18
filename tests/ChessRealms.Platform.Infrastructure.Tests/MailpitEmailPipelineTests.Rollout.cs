using System.Text.Json;

using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed partial class MailpitEmailPipelineTests
{
    private const string ConfirmationAddress = "confirmation@example.test";
    private const string ResetAddress = "reset@example.test";

    [Fact]
    public async Task ReplicasShareQuotasDeliveryHistoryAndCleanup()
    {
        await InitializeHostAsync();
        using var consumer = CreateHost();
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        string session = await EnqueueBothAsync(db);
        await using var reader = consumer.Services.CreateAsyncScope();
        var confirmation = reader.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
        Assert.Equal("Queued", (await confirmation.GetStatusAsync(session, Cancellation)).EmailConfirmation!.DeliveryStatus);
        Assert.Equal("RateLimited", (await confirmation.ResendAsync(session, Cancellation)).Code);
        await reader.ServiceProvider.GetRequiredService<IPasswordResetService>().RequestAsync(ResetAddress, Cancellation);

        var initial = await db.EmailConfirmationDeliveries.SingleAsync(Cancellation);
        var reset = await db.PasswordResetEmailDeliveries.SingleAsync(Cancellation);
        DateTimeOffset old = DateTimeOffset.UtcNow.AddDays(-8);
        db.EmailConfirmationDeliveries.Add(new() { UserId = initial.UserId, Status = "Sent", CreatedAt = old, ProcessedAt = old });
        db.PasswordResetEmailDeliveries.Add(new()
        {
            UserId = reset.UserId, SecurityStamp = reset.SecurityStamp, Status = "Failed", CreatedAt = old, ProcessedAt = old
        });
        await db.SaveChangesAsync(Cancellation);

        await consumer.StartAsync(Cancellation);
        try
        {
            await WaitForBothAsync(db, "Sent", 1);
            await using var check = _host.Services.CreateAsyncScope();
            var status = await check.ServiceProvider.GetRequiredService<IEmailConfirmationService>()
                .GetStatusAsync(session, Cancellation);
            Assert.Equal("Sent", status.EmailConfirmation!.DeliveryStatus);
            await FirstLinksAsync();
            Assert.Equal(initial.Id, await db.EmailConfirmationDeliveryAttempts.Select(a => a.DeliveryId).SingleAsync(Cancellation));
            Assert.Equal(reset.Id, await db.PasswordResetEmailDeliveryAttempts.Select(a => a.DeliveryId).SingleAsync(Cancellation));
        }
        finally
        {
            await consumer.StopAsync(Cancellation);
        }
    }

    [Fact]
    public async Task EnqueueReplacesOutstandingRequestsBeforeEitherWorkerStarts()
    {
        await InitializeHostAsync();
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            string session = await EnqueueBothAsync(db);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE identity."EmailConfirmationDeliveries" SET "CreatedAt" = clock_timestamp() - interval '2 minutes';
                UPDATE identity."PasswordResetEmailDeliveries" SET "CreatedAt" = clock_timestamp() - interval '2 minutes';
                """, Cancellation);
            Assert.Equal("Queued", (await ResendAsync(session)).Code);
            await RequestResetAsync(ResetAddress);
            Assert.True(await db.EmailConfirmationDeliveries.AnyAsync(
                d => d.Status == "Cancelled" && d.SupersededByDeliveryId != null, Cancellation));
            Assert.True(await db.PasswordResetEmailDeliveries.AnyAsync(
                d => d.Status == "Cancelled" && d.SupersededByDeliveryId != null, Cancellation));
        }
        await _host.StartAsync(Cancellation);
        await using var check = _host.Services.CreateAsyncScope();
        var database = check.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await WaitForBothAsync(database, "Sent", 2);
        AssertReplacement(await database.EmailConfirmationDeliveries.OrderBy(d => d.CreatedAt).ToArrayAsync(Cancellation));
        AssertReplacement(await database.PasswordResetEmailDeliveries.OrderBy(d => d.CreatedAt).ToArrayAsync(Cancellation));
        await FirstLinksAsync();

        static void AssertReplacement(EmailDelivery[] deliveries)
        {
            var older = deliveries[0];
            Assert.Equal("Cancelled", older.Status);
            Assert.Equal(EmailDeliveryReason.Superseded, older.OutcomeReason);
            Assert.Equal(deliveries[1].Id, older.SupersededByDeliveryId);
            Assert.Equal(0, older.AttemptCount);
            Assert.Equal("Sent", deliveries[1].Status);
            Assert.Equal(1, deliveries[1].AttemptCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplicaRecoversBothQueuesAndRejectsLateResults(bool acceptedBeforeInterruption)
    {
        var original = new PausedSender(acceptedBeforeInterruption);
        var recovery = new PausedSender(submit: true);
        await InitializeHostAsync(original.Register);
        using var peer = CreateHost(recovery.Register);
        await using var scope = peer.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<IdentityDbContext>();
        string session = await EnqueueBothAsync(db);
        var confirmation = await db.EmailConfirmationDeliveries.AsNoTracking().SingleAsync(Cancellation);
        var reset = await db.PasswordResetEmailDeliveries.AsNoTracking().SingleAsync(Cancellation);
        try
        {
            await _host.StartAsync(Cancellation);
            await original.WaitForBothAsync(Cancellation);
            (Uri Confirmation, Uri Reset)? first = acceptedBeforeInterruption ? await FirstLinksAsync() : null;
            Assert.Equal("Queued", (await StatusAsync(session)).EmailConfirmation!.DeliveryStatus);

            // Only the database deadlines move. The original workers still have time to try a late write.
            await ExpireBothAsync(db);
            await peer.StartAsync(Cancellation);
            await recovery.WaitForBothAsync(Cancellation);
            original.Resume();
            await _host.StopAsync(Cancellation);
            Assert.Equal("Processing", await db.EmailConfirmationDeliveries.Select(d => d.Status).SingleAsync(Cancellation));
            Assert.Equal("Processing", await db.PasswordResetEmailDeliveries.Select(d => d.Status).SingleAsync(Cancellation));

            recovery.Resume();
            await WaitForBothAsync(db, "Sent", 1);
            AssertRecovered(confirmation, await db.EmailConfirmationDeliveries.SingleAsync(Cancellation),
                await db.EmailConfirmationDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation));
            AssertRecovered(reset, await db.PasswordResetEmailDeliveries.SingleAsync(Cancellation),
                await db.PasswordResetEmailDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation));

            var links = first ?? await FirstLinksAsync();
            var confirmationQuery = QueryHelpers.ParseQuery(links.Confirmation.Query);
            var resetQuery = QueryHelpers.ParseQuery(links.Reset.Fragment[1..]);
            var confirm = services.GetRequiredService<IEmailConfirmationService>();
            Assert.Equal("EmailConfirmed", await confirm.ConfirmAsync(Guid.Parse(confirmationQuery["userId"].ToString()),
                confirmationQuery["token"].ToString(), Cancellation));
            var passwords = services.GetRequiredService<IPasswordResetService>();
            var request = new ResetPasswordRequest(Guid.Parse(resetQuery["userId"].ToString()),
                resetQuery["token"].ToString(), "Replacement-password8!");
            Assert.Equal("PasswordReset", (await passwords.ResetAsync(request, Cancellation)).Code);
            if (acceptedBeforeInterruption)
            {
                Assert.Equal(2, (await WaitForMessagesAsync(ConfirmationAddress, 2)).Length);
                JsonElement[] messages = await WaitForMessagesAsync(ResetAddress, 2);
                Assert.Equal(2, messages.Length);
                foreach (var message in messages)
                {
                    Uri link = await GetLinkAsync(message);
                    string token = QueryHelpers.ParseQuery(link.Fragment[1..])["token"].ToString();
                    await using var check = peer.Services.CreateAsyncScope();
                    var resetService = check.ServiceProvider.GetRequiredService<IPasswordResetService>();
                    Assert.Equal("InvalidResetToken", (await resetService.ResetAsync(request with { Token = token }, Cancellation)).Code);
                }
            }
        }
        finally
        {
            original.Resume();
            recovery.Resume();
            await peer.StopAsync(Cancellation);
        }

        static void AssertRecovered(EmailDelivery initial, EmailDelivery delivery, EmailDeliveryAttempt[] attempts)
        {
            Assert.Equal(initial.Id, delivery.Id);
            Assert.Equal(initial.CreatedAt, delivery.CreatedAt);
            DeliveryAssertions.Closed(delivery, attempts, 2);
            Assert.Equal(EmailAcceptance.Unknown, attempts[0].Outcome);
            Assert.Equal(EmailDeliveryReason.LeaseExpired, attempts[0].Reason);
            Assert.Equal(EmailAcceptance.Accepted, attempts[1].Outcome);
        }
    }

    private Task ExpireBothAsync(IdentityDbContext db) => db.Database.ExecuteSqlRawAsync("""
        UPDATE identity."EmailConfirmationDeliveries" SET "LeaseUntil" = clock_timestamp() WHERE "Status" = 'Processing';
        UPDATE identity."PasswordResetEmailDeliveries" SET "LeaseUntil" = clock_timestamp() WHERE "Status" = 'Processing';
        """, Cancellation);

    private sealed class PausedSender(bool submit) : IConfirmationEmailSender, IPasswordResetEmailSender
    {
        private readonly TaskCompletionSource _confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _reset = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SmtpConfirmationEmailSender _smtp = null!;

        public void Register(IServiceCollection services)
        {
            // Keep the original host from reclaiming the forced expiry while its sender is paused.
            services.Configure<IdentityEmailQueueOptions<ConfirmationEmailDispatcher>>(o => o.Concurrency = 1);
            services.AddSingleton(provider =>
            {
                _smtp = provider.GetRequiredService<SmtpConfirmationEmailSender>();
                return this;
            });
            services.AddSingleton<IConfirmationEmailSender>(provider => provider.GetRequiredService<PausedSender>());
            services.AddSingleton<IPasswordResetEmailSender>(provider => provider.GetRequiredService<PausedSender>());
        }

        public Task WaitForBothAsync(CancellationToken token) =>
            Task.WhenAll(_confirmation.Task, _reset.Task).WaitAsync(TimeSpan.FromSeconds(20), token);

        public void Resume() => _resume.TrySetResult();

        public Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken) =>
            PauseAsync(_confirmation, () => _smtp.SendAsync(email, cancellationToken), cancellationToken);

        public Task<EmailSendResult> SendPasswordResetAsync(string recipient, string link, CancellationToken cancellationToken) =>
            PauseAsync(_reset, () => ((IPasswordResetEmailSender)_smtp)
                .SendPasswordResetAsync(recipient, link, cancellationToken), cancellationToken);

        private async Task<EmailSendResult> PauseAsync(TaskCompletionSource entered,
            Func<Task<EmailSendResult>> send, CancellationToken token)
        {
            var result = submit ? await send() : EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted);
            entered.SetResult();
            await _resume.Task.WaitAsync(token);
            return result;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CompatibleRollbackDrainsRequeuedAndAbandonedWorkWithinBudget(int recoveries)
    {
        // Step each consumer explicitly to restart at the commit boundaries.
        var interrupted = new PausedSender(submit: false);
        interrupted.Resume();
        await InitializeHostAsync(interrupted.Register);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await EnqueueBothAsync(db);
            await DispatchBothAsync(scope.ServiceProvider, expected: true);
        }

        Restart();
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            AssertQueued(await db.EmailConfirmationDeliveries.SingleAsync(Cancellation));
            AssertQueued(await db.PasswordResetEmailDeliveries.SingleAsync(Cancellation));
            if (recoveries == 1)
            {
                var confirmations = new ConfirmationEmailQueue(db);
                var options = scope.ServiceProvider.GetRequiredService<IOptions<PasswordResetOptions>>().Value;
                var resets = new PasswordResetEmailQueue(db, options);
                using var confirmationBudget = Budget(scope.ServiceProvider);
                using var resetBudget = Budget(scope.ServiceProvider);
                Assert.Equal(2, (await confirmations.ClaimAsync(confirmationBudget)).Claim!.AttemptNumber);
                Assert.Equal(2, (await resets.ClaimAsync(resetBudget)).Claim!.AttemptNumber);
            }
        }

        if (recoveries == 1)
        {
            Restart();
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await DispatchBothAsync(scope.ServiceProvider, expected: false);
                await ExpireBothAsync(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
            }
            Restart();
        }

        await using var final = _host.Services.CreateAsyncScope();
        await DispatchBothAsync(final.ServiceProvider, expected: true);
        await DispatchBothAsync(final.ServiceProvider, expected: false);
        var database = final.ServiceProvider.GetRequiredService<IdentityDbContext>();
        AssertDrained(await database.EmailConfirmationDeliveries.SingleAsync(Cancellation),
            await database.EmailConfirmationDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation));
        AssertDrained(await database.PasswordResetEmailDeliveries.SingleAsync(Cancellation),
            await database.PasswordResetEmailDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation));
        using var messages = JsonDocument.Parse(await _mailpitApi.GetStringAsync("/api/v1/messages", Cancellation));
        Assert.Equal(0, messages.RootElement.GetProperty("total").GetInt32());

        void Restart()
        {
            _host.Dispose();
            _host = CreateHost(services =>
            {
                if (recoveries == 0)
                {
                    services.Configure<IdentityEmailDispatchOptions>(options => options.MaxRecoveries = 0);
                }
            });
        }

        IdentityEmailDispatchBudget Budget(IServiceProvider services) =>
            new(Cancellation, services.GetRequiredService<IOptions<IdentityEmailDispatchOptions>>().Value, TimeProvider.System);

        async Task DispatchBothAsync(IServiceProvider services, bool expected)
        {
            using var budget = Budget(services);
            Assert.Equal(expected, await services.GetRequiredService<ConfirmationEmailDispatcher>().DispatchNextAsync(Cancellation));
            Assert.Equal(expected, await services.GetRequiredService<PasswordResetEmailDispatcher>().DispatchNextAsync(budget));
        }

        static void AssertQueued(EmailDelivery delivery)
        {
            Assert.Equal("Queued", delivery.Status);
            Assert.NotNull(delivery.AvailableAt);
            Assert.Equal(1, delivery.AttemptCount);
        }

        void AssertDrained(EmailDelivery delivery, EmailDeliveryAttempt[] attempts)
        {
            DeliveryAssertions.Closed(delivery, attempts, 1 + recoveries);
            Assert.Equal(recoveries == 0 ? "Failed" : "Uncertain", delivery.Status);
            Assert.Null(delivery.AvailableAt);
            Assert.NotNull(delivery.ProcessedAt);
            Assert.Equal(EmailDeliveryReason.TransportInterrupted, attempts[0].Reason);
            if (recoveries == 1)
            {
                Assert.Equal(EmailDeliveryReason.LeaseExpired, attempts[1].Reason);
            }
        }
    }

    private async Task<string> EnqueueBothAsync(IdentityDbContext db)
    {
        db.Users.Add(new()
        {
            Email = ResetAddress, NormalizedEmail = ResetAddress.ToUpperInvariant(),
            UserName = "reset", NormalizedUserName = "RESET", EmailConfirmed = true, SecurityStamp = "test-stamp"
        });
        await db.SaveChangesAsync(Cancellation);
        await using var scope = _host.Services.CreateAsyncScope();
        var registration = await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new(ConfirmationAddress, "confirmation", Password), Cancellation);
        Assert.Empty(registration.Errors);
        await scope.ServiceProvider.GetRequiredService<IPasswordResetService>().RequestAsync(ResetAddress, Cancellation);
        return registration.EmailConfirmation!.SessionToken!;
    }

    private async Task WaitForBothAsync(IdentityDbContext db, string status, int rows)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (await db.EmailConfirmationDeliveries.CountAsync(timeout.Token) != rows
            || await db.PasswordResetEmailDeliveries.CountAsync(timeout.Token) != rows
            || !await db.EmailConfirmationDeliveries.AnyAsync(d => d.Status == status, timeout.Token)
            || !await db.PasswordResetEmailDeliveries.AnyAsync(d => d.Status == status, timeout.Token))
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    private async Task<(Uri Confirmation, Uri Reset)> FirstLinksAsync()
    {
        var confirmations = await WaitForMessagesAsync(ConfirmationAddress, 1);
        var resets = await WaitForMessagesAsync(ResetAddress, 1);
        return (await GetConfirmationLinkAsync(Assert.Single(confirmations)), await GetLinkAsync(Assert.Single(resets)));
    }
}
