using System.Data;
using System.Security.Cryptography;

using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Jwt;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class ConfirmationEmailLeaseTests(ConfirmationEmailLeaseTests.Postgres postgres)
    : IClassFixture<ConfirmationEmailLeaseTests.Postgres>, IAsyncLifetime
{
    private const string Email = "player@example.test";
    private const string Password = "Strong-password9!";
    private static readonly EmailSendResult Interrupted = EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted);
    private readonly Sender _sender = new();
    private readonly IdentityEmailDispatchOptions _options = new();
    private IHost _host = null!;
    private AsyncServiceScope _scope;
    private IdentityDbContext _db = null!;
    private ConfirmationEmailQueue _queue = null!;
    private CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        using RSA rsa = RSA.Create(2048);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = postgres.Database.GetConnectionString(),
            ["Identity:Jwt:SigningKeyId"] = "test-key",
            ["Identity:Jwt:PrivateKeyPem"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["Identity:EmailConfirmation:UseDeliveryLeases"] = "true",
            ["Identity:EmailConfirmation:MaxDeliveriesPerWindow"] = "3"
        });
        builder.AddInfrastructure();
        builder.Services.AddIdentityLogin(builder.Configuration);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IConfirmationEmailSender>(_sender);
        builder.Services.AddIdentityEmailWorkers();
        _host = builder.Build();
        _scope = _host.Services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        _queue = new(_db);
        await _db.Database.MigrateAsync(Token);
        await _db.Users.ExecuteDeleteAsync(Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        _host.Dispose();
    }

    [Theory]
    [InlineData(false, "timeout", "Failed")]
    [InlineData(true, "accept", "Sent")]
    [InlineData(true, "reject", "Uncertain")]
    [InlineData(false, "crash", "Uncertain")]
    [InlineData(true, "crash", "Uncertain")]
    public async Task RecordedInterruptionRequeuesOnlyOnceAndPreservesQuota(bool unknown, string next, string expected)
    {
        string session = await RegisterAsync();
        var initial = await DeliveryAsync();
        var service = _scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
        var deadline = (await service.GetStatusAsync(session, Token)).EmailConfirmation!.ResendAvailableAt;
        _sender.Result = unknown ? EmailSendResult.Unknown : Interrupted;
        Assert.True(await DispatchAsync());
        var queued = await DeliveryAsync();
        Assert.Equal("Queued", queued.Status);
        Assert.NotNull(queued.AvailableAt);
        Assert.Null(queued.ProcessedAt);
        Assert.Null(queued.LeaseUntil);
        Assert.Equal(queued.AvailableAt, Assert.Single(await AttemptsAsync()).FinishedAt);
        if (next == "crash")
        {
            await ClaimAsync();
            Assert.False(await DispatchAsync());
            await ExpireAsync();
        }
        _sender.Result = next switch
        {
            "accept" => EmailSendResult.Accepted,
            "reject" => EmailSendResult.NotAccepted(EmailSendFailure.PermanentRejection),
            _ => Interrupted
        };
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());

        var final = await DeliveryAsync();
        Assert.Equal(initial.Id, final.Id);
        Assert.Equal(initial.CreatedAt, final.CreatedAt);
        Assert.All(_sender.Ids, id => Assert.Equal(initial.Id, id));
        Assert.Equal(expected, final.Status);
        Assert.Null(final.AvailableAt);
        Assert.NotNull(final.ProcessedAt);
        var attempts = await AttemptsAsync();
        DeliveryAssertions.Closed(final, attempts, 2);
        Assert.Equal(unknown ? EmailAcceptance.Unknown : EmailAcceptance.NotAccepted, attempts[0].Outcome);
        Assert.Equal(next == "crash" ? EmailAcceptance.Unknown : _sender.Result.Acceptance, attempts[1].Outcome);
        var feedback = (await service.GetStatusAsync(session, Token)).EmailConfirmation!;
        Assert.Equal(expected, feedback.DeliveryStatus);
        Assert.Equal(deadline, feedback.ResendAvailableAt);
        Assert.Equal(expected == "Failed" ? "ProviderFailure" : null, feedback.FailureCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TwoClientsCannotFinishExpiredOrReclaimedWork(int recoveries)
    {
        await RegisterAsync();
        _options.MaxRecoveries = recoveries;
        var first = await ClaimAsync();
        await using var other = _host.Services.CreateAsyncScope();
        var replica = new ConfirmationEmailQueue(other.ServiceProvider.GetRequiredService<IdentityDbContext>());
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        Assert.False((await replica.ClaimAsync(budget)).Handled);
        var row = await DeliveryAsync();
        DeliveryAssertions.Owns(row, Assert.Single(await AttemptsAsync()), first.DeliveryId, 1);
        Assert.False(first.Owns(row, first.LeaseUntil));
        Assert.False(first.Owns(row, first.LeaseUntil.AddTicks(1)));
        await ExpireAsync();
        Assert.False(await _queue.FinishAsync(first, EmailSendResult.Accepted, budget));
        Assert.Null(Assert.Single(await AttemptsAsync()).FinishedAt);
        var (handled, second) = await replica.ClaimAsync(budget);
        Assert.True(handled);
        if (recoveries == 1)
        {
            Assert.NotNull(second);
            DeliveryAssertions.Owns(await DeliveryAsync(), (await AttemptsAsync())[1], first.DeliveryId, 2);
            Assert.False(await _queue.FinishAsync(first, EmailSendResult.Accepted, budget));
            Assert.Null((await AttemptsAsync())[1].FinishedAt);
            Assert.True(await replica.FinishAsync(second, EmailSendResult.Unknown, budget));
        }
        else
        {
            Assert.Null(second);
        }
        Assert.False((await replica.ClaimAsync(budget)).Handled);
        var attempts = await AttemptsAsync();
        Assert.Equal(EmailDeliveryReason.LeaseExpired, attempts[0].Reason);
        Assert.Equal(EmailAcceptance.Unknown, attempts[0].Outcome);
        DeliveryAssertions.Closed(await DeliveryAsync(), attempts, recoveries + 1);
        Assert.Equal("Uncertain", (await DeliveryAsync()).Status);
    }

    [Fact]
    public async Task SenderHoldsNoConnectionAndRunningRequestCanBeReplaced()
    {
        string session = await RegisterAsync();
        await AgeAsync();
        _sender.Pause = true;
        await using var worker = _host.Services.CreateAsyncScope();
        var context = worker.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Task<bool> dispatch = worker.ServiceProvider.GetRequiredService<ConfirmationEmailDispatcher>().DispatchNextAsync(Token);
        try
        {
            await _sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Null(context.Database.CurrentTransaction);
            Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
            Assert.False(await DispatchAsync());
            Assert.Equal("Queued", (await ResendAsync(session)).Code);
        }
        finally
        {
            _sender.Resume.TrySetResult();
            await dispatch;
        }
        var rows = await RowsAsync();
        Assert.Equal(rows[1].Id, rows[0].SupersededByDeliveryId);
        Assert.Equal("Sent", rows[0].Status);
        Assert.Equal("Queued", rows[1].Status);
        var status = await _scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>().GetStatusAsync(session, Token);
        Assert.Equal("Queued", status.EmailConfirmation!.DeliveryStatus);
    }

    [Fact]
    public async Task QueueOrdersByAvailabilityThenIdAndSkipsLockedHead()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ConfirmationEmailDelivery Add(DateTimeOffset created)
        {
            var user = new PlatformUser { SecurityStamp = "test" };
            _db.Users.Add(user);
            var delivery = new ConfirmationEmailDelivery { UserId = user.Id, CreatedAt = created };
            _db.EmailConfirmationDeliveries.Add(delivery);
            return delivery;
        }

        var recovery = Add(now.AddMinutes(-6));
        var abandoned = Add(now.AddMinutes(-5));
        var tie = Enumerable.Range(0, 3).Select(_ => Add(now.AddMinutes(-4))).OrderBy(d => d.Id).ToArray();
        Add(now.AddMinutes(10));
        await _db.SaveChangesAsync(Token);
        var first = await ClaimAsync();
        Assert.Equal(recovery.Id, first.DeliveryId);
        var crash = await ClaimAsync();
        Assert.Equal(abandoned.Id, crash.DeliveryId);
        await _db.EmailConfirmationDeliveries.Where(d => d.Id == abandoned.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.LeaseUntil, now.AddMinutes(-1)), Token);
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        Assert.True(await _queue.FinishAsync(first, Interrupted, budget));

        await using (var other = _host.Services.CreateAsyncScope())
        {
            var client = other.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await using var transaction = await client.Database.BeginTransactionAsync(Token);
            await client.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT "Id" FROM identity."EmailConfirmationDeliveries" WHERE "Id" = {tie[0].Id} FOR UPDATE
                """, Token);
            Assert.Equal(tie[1].Id, (await ClaimAsync()).DeliveryId);
        }
        Assert.Equal(tie[0].Id, (await ClaimAsync()).DeliveryId);
        Assert.Equal(tie[2].Id, (await ClaimAsync()).DeliveryId);
        Assert.Equal(abandoned.Id, (await ClaimAsync()).DeliveryId);
        Assert.Equal(recovery.Id, (await ClaimAsync()).DeliveryId);
        Assert.False((await _queue.ClaimAsync(budget)).Handled);
    }

    [Theory]
    [InlineData("confirmed")]
    [InlineData("superseded")]
    [InlineData("short")]
    public async Task LastCheckPreventsSubmissionAndFinalizesWithCancelledAttemptToken(string change)
    {
        string session = await RegisterAsync();
        var claim = await ClaimAsync();
        Assert.True(await _queue.CanSendAsync(claim, _options.FinalizeTimeout, Token));
        if (change == "confirmed")
        {
            await _db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.EmailConfirmed, true), Token);
        }
        else if (change == "superseded")
        {
            await AgeAsync();
            Assert.Equal("Queued", (await ResendAsync(session)).Code);
        }
        else
        {
            await _db.Database.ExecuteSqlRawAsync("""
                UPDATE identity."EmailConfirmationDeliveries" SET "LeaseUntil" = clock_timestamp() + interval '4 seconds'
                """, Token);
        }
        Assert.False(await _queue.CanSendAsync(claim, _options.FinalizeTimeout, Token));
        using var budget = new IdentityEmailDispatchBudget(new CancellationToken(true), _options, TimeProvider.System);
        Assert.True(await _queue.FinishAsync(claim, null, budget));
        var original = (await RowsAsync())[0];
        Assert.Equal(change == "short" ? "Queued" : "Cancelled", original.Status);
        Assert.Equal(EmailAcceptance.NotAccepted, Assert.Single(await AttemptsAsync()).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementChainSurvivesEitherCleanupOrderAndStaysWithinAccountAndQueue(bool newestFirst)
    {
        string session = await RegisterAsync();
        var first = await DeliveryAsync();
        _db.PasswordResetEmailDeliveries.Add(new() { UserId = first.UserId, CreatedAt = first.CreatedAt, SecurityStamp = "old" });
        var other = new PlatformUser { SecurityStamp = "other" };
        _db.Users.Add(other);
        _db.EmailConfirmationDeliveries.Add(new() { UserId = other.Id, CreatedAt = first.CreatedAt.AddDays(1) });
        await _db.SaveChangesAsync(Token);

        async Task<string> SignInAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var login = await scope.ServiceProvider.GetRequiredService<ILoginService>().LoginAsync(new(Email, Password), Token);
            Assert.Equal("EmailNotConfirmed", login.Code);
            return login.EmailConfirmation!.SessionToken!;
        }

        string secondSession = await SignInAsync();
        Assert.Equal("RateLimited", (await ResendAsync(secondSession)).Code);
        Assert.Null((await RowsAsync())[0].SupersededByDeliveryId);
        _sender.Result = EmailSendResult.Unknown;
        Assert.True(await DispatchAsync());
        await AgeAsync();
        await SignInAsync();
        await AgeAsync();
        Assert.Equal("Queued", (await ResendAsync(session)).Code);
        await AgeAsync();
        Assert.Equal("RateLimited", (await ResendAsync(secondSession)).Code);
        _sender.Result = EmailSendResult.NotAccepted(EmailSendFailure.PermanentRejection);
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());

        var rows = await RowsAsync();
        Assert.Equal(4, rows.Length);
        Assert.Equal("Uncertain", rows[0].Status);
        Assert.Equal(EmailDeliveryReason.Superseded, rows[0].OutcomeReason);
        Assert.Equal(rows[1].Id, rows[0].SupersededByDeliveryId);
        Assert.Equal("Cancelled", rows[1].Status);
        Assert.Equal(rows[2].Id, rows[1].SupersededByDeliveryId);
        Assert.Equal("Failed", rows[2].Status);
        Assert.Null(rows[2].SupersededByDeliveryId);
        Assert.Equal("Queued", rows[3].Status);
        Assert.Null(rows[3].SupersededByDeliveryId);
        Assert.Null((await _db.PasswordResetEmailDeliveries.AsNoTracking().SingleAsync(Token)).SupersededByDeliveryId);
        foreach (var token in new[] { session, secondSession })
        {
            var status = await _scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>().GetStatusAsync(token, Token);
            Assert.Equal("Failed", status.EmailConfirmation!.DeliveryStatus);
        }

        var cleanup = _scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>();
        foreach (int index in newestFirst ? new[] { 2, 1, 0 } : new[] { 0, 1, 2 })
        {
            await _db.EmailConfirmationDeliveries.Where(d => d.Id == rows[index].Id)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.ProcessedAt, DateTimeOffset.UtcNow.AddDays(-8)), Token);
            await cleanup.RunBatchAsync(Token);
            Assert.DoesNotContain(await RowsAsync(), d => d.Id == rows[index].Id);
            if (newestFirst && index > 0)
            {
                Assert.Equal(rows[index].Id, (await RowsAsync())[index - 1].SupersededByDeliveryId);
            }
            Assert.False(await DispatchAsync());
        }
        Assert.Empty(await AttemptsAsync());
    }

    [Fact]
    public async Task FailedEnqueueRollsBackSupersession()
    {
        await RegisterAsync();
        await AgeAsync();
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await using var transaction = await database.Database.BeginTransactionAsync(Token);
            var user = await database.Users.FromSqlRaw("""SELECT * FROM identity."AspNetUsers" FOR UPDATE""").SingleAsync(Token);
            await scope.ServiceProvider.GetRequiredService<EmailConfirmationService>().CreateSessionAsync(user.Id, Token);
            Assert.True(await database.EmailConfirmationDeliveries.AnyAsync(d => d.SupersededByDeliveryId != null, Token));
            await transaction.RollbackAsync(Token);
        }
        Assert.Null((await DeliveryAsync()).SupersededByDeliveryId);
        Assert.True(await DispatchAsync());
        Assert.Equal("Sent", (await DeliveryAsync()).Status);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SuppressedWriteRollsBackBothRows(bool claiming, bool suppressDelivery)
    {
        await RegisterAsync();
        ConfirmationClaim? claim = claiming ? null : await ClaimAsync();
        await _db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION identity.skip_write() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN RETURN NULL; END';
            """, Token);
        await _db.Database.ExecuteSqlRawAsync(suppressDelivery
            ? """CREATE TRIGGER skip BEFORE UPDATE ON identity."EmailConfirmationDeliveries" FOR EACH ROW EXECUTE FUNCTION identity.skip_write()"""
            : """CREATE TRIGGER skip BEFORE INSERT OR UPDATE ON identity."EmailConfirmationDeliveryAttempts" FOR EACH ROW EXECUTE FUNCTION identity.skip_write()""", Token);
        try
        {
            using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
            if (claim is null)
            {
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _queue.ClaimAsync(budget));
                Assert.Equal("Queued", (await DeliveryAsync()).Status);
                Assert.Equal(0, (await DeliveryAsync()).AttemptCount);
                Assert.Empty(await AttemptsAsync());
            }
            else
            {
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
                    _queue.FinishAsync(claim, EmailSendResult.Accepted, budget));
                Assert.Equal("Processing", (await DeliveryAsync()).Status);
                DeliveryAssertions.Owns(await DeliveryAsync(), Assert.Single(await AttemptsAsync()), claim.DeliveryId, 1);
            }
        }
        finally
        {
            await _db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS skip ON identity."EmailConfirmationDeliveries";
                DROP TRIGGER IF EXISTS skip ON identity."EmailConfirmationDeliveryAttempts";
                """, Token);
        }
    }

    [Fact]
    public async Task FinishReadsTheClockAfterWaitingForTheLock()
    {
        await RegisterAsync();
        var claim = await ClaimAsync();
        await using var other = _host.Services.CreateAsyncScope();
        var blocker = other.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await using var transaction = await blocker.Database.BeginTransactionAsync(Token);
        await blocker.Database.ExecuteSqlRawAsync("""SELECT * FROM identity."EmailConfirmationDeliveries" FOR UPDATE""", Token);
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        var finish = _queue.FinishAsync(claim, EmailSendResult.Accepted, budget);
        // Make the persisted deadline fall between the start and the end of the lock wait.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        while (!await blocker.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM pg_locks WHERE NOT granted AND locktype = 'transactionid'
                AND transactionid = pg_current_xact_id()::xid) AS "Value"
            """).SingleAsync(deadline.Token))
        {
            await Task.Delay(10, deadline.Token);
        }
        await blocker.Database.ExecuteSqlRawAsync("""
            UPDATE identity."EmailConfirmationDeliveries" SET "LeaseUntil" = clock_timestamp()
            """, Token);
        await transaction.CommitAsync(Token);
        Assert.False(await finish);
        Assert.Equal("Processing", (await DeliveryAsync()).Status);
        Assert.Null(Assert.Single(await AttemptsAsync()).FinishedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZeroRecoveriesStopsAfterFirstInterruption(bool unknown)
    {
        await RegisterAsync();
        _options.MaxRecoveries = 0;
        _sender.Result = unknown ? EmailSendResult.Unknown : Interrupted;
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());
        var row = await DeliveryAsync();
        Assert.Equal(unknown ? "Uncertain" : "Failed", row.Status);
        DeliveryAssertions.Closed(row, await AttemptsAsync(), 1);
    }

    [Fact]
    public async Task CleanupOfFailedReplacementDoesNotReviveAnAbandonedSend()
    {
        string session = await RegisterAsync();
        var first = await ClaimAsync();
        await AgeAsync();
        Assert.Equal("Queued", (await ResendAsync(session)).Code);
        _sender.Result = EmailSendResult.NotAccepted(EmailSendFailure.TemporaryRejection);
        Assert.True(await DispatchAsync());
        Guid replacement = Assert.Single(_sender.Ids);
        await _db.EmailConfirmationDeliveries.Where(d => d.Id == replacement)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.ProcessedAt, DateTimeOffset.UtcNow.AddDays(-8)), Token);
        await _scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>().RunBatchAsync(Token);
        Assert.Equal(replacement, (await DeliveryAsync()).SupersededByDeliveryId);
        await ExpireAsync();
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());
        Assert.Single(_sender.Ids);
        var original = await DeliveryAsync();
        Assert.Equal(first.DeliveryId, original.Id);
        Assert.Equal("Uncertain", original.Status);
        Assert.Equal(EmailDeliveryReason.Superseded, original.OutcomeReason);
        Assert.Equal(EmailDeliveryReason.LeaseExpired, Assert.Single(await AttemptsAsync()).Reason);
    }

    [Fact]
    public async Task ActivationSkipsOlderUnmarkedBacklog()
    {
        await RegisterAsync();
        await AgeAsync();
        var original = await DeliveryAsync();
        var latest = new ConfirmationEmailDelivery { UserId = original.UserId, CreatedAt = original.CreatedAt.AddMinutes(1) };
        _db.EmailConfirmationDeliveries.Add(latest);
        await _db.SaveChangesAsync(Token);
        Assert.True(await DispatchAsync());
        Assert.Empty(_sender.Ids);
        var skipped = (await RowsAsync())[0];
        Assert.Equal("Cancelled", skipped.Status);
        Assert.Equal(latest.Id, skipped.SupersededByDeliveryId);
        Assert.True(await DispatchAsync());
        Assert.Equal(latest.Id, Assert.Single(_sender.Ids));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledSenderStillPersistsKnownResult(bool accepted)
    {
        await RegisterAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _sender.Cancel = cancellation;
        _sender.Result = accepted ? EmailSendResult.Accepted : Interrupted;
        var dispatcher = _scope.ServiceProvider.GetRequiredService<ConfirmationEmailDispatcher>();
        Assert.True(await dispatcher.DispatchNextAsync(cancellation.Token));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(accepted ? "Sent" : "Queued", (await DeliveryAsync()).Status);
        Assert.Equal(_sender.Result.Acceptance, Assert.Single(await AttemptsAsync()).Outcome);
    }

    private async Task<string> RegisterAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new(Email, "player", Password), Token);
        return result.EmailConfirmation!.SessionToken!;
    }

    private async Task<ConfirmationSessionResult> ResendAsync(string session)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>().ResendAsync(session, Token);
    }

    private async Task<bool> DispatchAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        IIdentityEmailDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<ConfirmationEmailDispatcher>();
        return await dispatcher.DispatchNextAsync(budget);
    }

    private async Task<ConfirmationClaim> ClaimAsync()
    {
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        return Assert.IsType<ConfirmationClaim>((await _queue.ClaimAsync(budget)).Claim);
    }

    private Task<ConfirmationEmailDelivery> DeliveryAsync() => _db.EmailConfirmationDeliveries.AsNoTracking().SingleAsync(Token);
    private Task<ConfirmationEmailDelivery[]> RowsAsync() =>
        _db.EmailConfirmationDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ToArrayAsync(Token);
    private Task<ConfirmationEmailDeliveryAttempt[]> AttemptsAsync() =>
        _db.EmailConfirmationDeliveryAttempts.AsNoTracking().OrderBy(a => a.AttemptNumber).ToArrayAsync(Token);

    private Task AgeAsync() => _db.EmailConfirmationDeliveries
        .ExecuteUpdateAsync(set => set.SetProperty(d => d.CreatedAt, d => d.CreatedAt.AddMinutes(-2)), Token);

    private Task ExpireAsync() => _db.Database.ExecuteSqlRawAsync("""
        UPDATE identity."EmailConfirmationDeliveries" SET "LeaseUntil" = clock_timestamp() WHERE "Status" = 'Processing'
        """, Token);

    public sealed class Postgres : IAsyncLifetime
    {
        public PostgreSqlContainer Database { get; } = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
        public async ValueTask InitializeAsync() => await Database.StartAsync(TestContext.Current.CancellationToken);
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class Sender : IConfirmationEmailSender
    {
        public List<Guid> Ids { get; } = [];
        public EmailSendResult Result { get; set; } = EmailSendResult.Accepted;
        public bool Pause { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken)
        {
            Ids.Add(email.DeliveryId);
            if (Cancel is not null)
            {
                Cancel.Cancel();
                throw new EmailSendCanceledException(Result, cancellationToken);
            }
            if (Pause)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return Result;
        }
    }
}
