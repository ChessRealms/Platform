using System.Buffers.Binary;
using System.Data;
using System.Text;

using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class PasswordResetEmailLeaseTests(PasswordResetEmailLeaseTests.Postgres postgres)
    : IClassFixture<PasswordResetEmailLeaseTests.Postgres>, IAsyncLifetime
{
    private const string Email = "player@example.test";
    private static readonly EmailSendResult Interrupted = EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted);
    private readonly Diagnostics _diagnostics = new();
    private readonly Sender _sender = new();
    private readonly IdentityEmailDispatchOptions _options = new();
    private IHost _host = null!;
    private AsyncServiceScope _scope;
    private IdentityDbContext _db = null!;
    private PasswordResetEmailQueue _queue = null!;
    private PasswordResetOptions _reset = null!;
    private CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = postgres.Database.GetConnectionString(),
            ["Identity:PasswordReset:ResetUrl"] = "https://example.test/reset",
            ["Identity:PasswordReset:UseDeliveryLeases"] = "true"
        });
        builder.AddPlatformIdentity();
        builder.Services.AddSingleton<ILogger<PasswordResetEmailDispatcher>>(_diagnostics);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IPasswordResetEmailSender>(_sender);
        _host = builder.Build();
        _scope = _host.Services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        _reset = _scope.ServiceProvider.GetRequiredService<IOptions<PasswordResetOptions>>().Value;
        _queue = new(_db, _reset);
        await _db.Database.MigrateAsync(Token);
        await _db.Users.ExecuteDeleteAsync(Token);
        _db.Users.Add(new()
        {
            UserName = "player", NormalizedUserName = "PLAYER", Email = Email, NormalizedEmail = Email.ToUpperInvariant(),
            EmailConfirmed = true, SecurityStamp = "original-stamp"
        });
        await _db.SaveChangesAsync(Token);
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
        await RequestAsync();
        var initial = await DeliveryAsync();
        await RequestAsync();
        Assert.Null((await DeliveryAsync()).SupersededByDeliveryId);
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
        Assert.Equal(initial.SecurityStamp, final.SecurityStamp);
        Assert.Equal(expected, final.Status);
        Assert.Null(final.AvailableAt);
        Assert.NotNull(final.ProcessedAt);
        var attempts = await AttemptsAsync();
        DeliveryAssertions.Closed(final, attempts, 2);
        Assert.Equal(unknown ? EmailAcceptance.Unknown : EmailAcceptance.NotAccepted, attempts[0].Outcome);
        Assert.Equal(next == "crash" ? EmailAcceptance.Unknown : _sender.Result.Acceptance, attempts[1].Outcome);
        await RequestAsync();
        Assert.Equal(initial.Id, (await DeliveryAsync()).Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TwoClientsCannotFinishExpiredOrReclaimedWork(int recoveries)
    {
        await RequestAsync();
        _options.MaxRecoveries = recoveries;
        var first = await ClaimAsync();
        await using var other = _host.Services.CreateAsyncScope();
        var replica = new PasswordResetEmailQueue(other.ServiceProvider.GetRequiredService<IdentityDbContext>(), _reset);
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
        await RequestAsync();
        await AgeAsync();
        _sender.Pause = true;
        await using var worker = _host.Services.CreateAsyncScope();
        var context = worker.ServiceProvider.GetRequiredService<IdentityDbContext>();
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        Task<bool> dispatch = worker.ServiceProvider.GetRequiredService<PasswordResetEmailDispatcher>().DispatchNextAsync(budget);
        try
        {
            await _sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Null(context.Database.CurrentTransaction);
            Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
            Assert.False(await DispatchAsync());
            await RequestAsync();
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
        Assert.Equal(1, _sender.Calls);
    }

    [Fact]
    public async Task QueueOrdersByAvailabilityThenIdAndSkipsLockedHead()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PasswordResetEmailDelivery Add(DateTimeOffset created)
        {
            var user = new PlatformUser { SecurityStamp = "test", Email = Email, EmailConfirmed = true };
            _db.Users.Add(user);
            var delivery = new PasswordResetEmailDelivery { UserId = user.Id, CreatedAt = created, SecurityStamp = "test" };
            _db.PasswordResetEmailDeliveries.Add(delivery);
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
        await _db.PasswordResetEmailDeliveries.Where(d => d.Id == abandoned.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.LeaseUntil, now.AddMinutes(-1)), Token);
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        Assert.True(await _queue.FinishAsync(first, Interrupted, budget));

        await using (var other = _host.Services.CreateAsyncScope())
        {
            var client = other.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await using var transaction = await client.Database.BeginTransactionAsync(Token);
            await client.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT "Id" FROM identity."PasswordResetEmailDeliveries" WHERE "Id" = {tie[0].Id} FOR UPDATE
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
    [InlineData("unconfirmed")]
    [InlineData("stamp")]
    [InlineData("url")]
    [InlineData("age")]
    [InlineData("superseded")]
    [InlineData("short")]
    public async Task LastCheckPreventsSubmissionAndFinalizesWithCancelledAttemptToken(string change)
    {
        await RequestAsync();
        var claim = await ClaimAsync();
        var user = await _db.Users.AsNoTracking().SingleAsync(Token);
        Assert.True(await _queue.CanSendAsync(claim, user, _options.FinalizeTimeout, Token));
        if (change == "unconfirmed")
        {
            await _db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.EmailConfirmed, false), Token);
        }
        else if (change == "stamp")
        {
            await _db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.SecurityStamp, "changed"), Token);
        }
        else if (change == "url")
        {
            _reset.ResetUrl = null;
        }
        else if (change == "age")
        {
            await ExpireRequestAsync();
        }
        else if (change == "superseded")
        {
            await AgeAsync();
            await RequestAsync();
        }
        else
        {
            await _db.Database.ExecuteSqlRawAsync("""
                UPDATE identity."PasswordResetEmailDeliveries" SET "LeaseUntil" = clock_timestamp() + interval '4 seconds'
                """, Token);
        }
        Assert.False(await _queue.CanSendAsync(claim, user, _options.FinalizeTimeout, Token));
        using var budget = new IdentityEmailDispatchBudget(new CancellationToken(true), _options, TimeProvider.System);
        Assert.True(await _queue.FinishAsync(claim, null, budget));
        var original = (await RowsAsync())[0];
        Assert.Equal(change == "short" ? "Queued" : "Cancelled", original.Status);
        Assert.Equal(EmailAcceptance.NotAccepted, Assert.Single(await AttemptsAsync()).Outcome);
    }

    [Fact]
    public async Task ReplacementPreservesFirstMarkerAndOnlyChangesThisAccountsResetQueue()
    {
        await RequestAsync();
        var first = await DeliveryAsync();
        _sender.Result = EmailSendResult.Unknown;
        Assert.True(await DispatchAsync());
        var other = new PlatformUser { SecurityStamp = "other" };
        _db.Users.Add(other);
        _db.PasswordResetEmailDeliveries.Add(new()
        {
            UserId = other.Id, SecurityStamp = "other", CreatedAt = first.CreatedAt.AddDays(1)
        });
        _db.EmailConfirmationDeliveries.Add(new() { UserId = first.UserId, CreatedAt = first.CreatedAt });
        await _db.SaveChangesAsync(Token);
        await AgeAsync();
        await RequestAsync();
        await AgeAsync();
        await RequestAsync();

        var rows = await RowsAsync();
        Assert.Equal(4, rows.Length);
        Assert.Equal("Uncertain", rows[0].Status);
        Assert.Equal(EmailDeliveryReason.Superseded, rows[0].OutcomeReason);
        Assert.Equal(rows[1].Id, rows[0].SupersededByDeliveryId);
        Assert.Equal("Cancelled", rows[1].Status);
        Assert.Equal(rows[2].Id, rows[1].SupersededByDeliveryId);
        Assert.All(rows.Skip(2), row =>
        {
            Assert.Equal("Queued", row.Status);
            Assert.Null(row.SupersededByDeliveryId);
        });
        var confirmation = await _db.EmailConfirmationDeliveries.AsNoTracking().SingleAsync(Token);
        Assert.Equal("Queued", confirmation.Status);
        Assert.Null(confirmation.SupersededByDeliveryId);
    }

    [Fact]
    public async Task FailedInsertRollsBackReplacement()
    {
        await RequestAsync();
        await AgeAsync();
        await _db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION identity.fail_insert() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'Synthetic failure'; END $$;
            CREATE TRIGGER fail_insert BEFORE INSERT ON identity."PasswordResetEmailDeliveries"
                FOR EACH ROW EXECUTE FUNCTION identity.fail_insert()
            """, Token);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(RequestAsync);
        }
        finally
        {
            await _db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER fail_insert ON identity."PasswordResetEmailDeliveries"
                """, Token);
        }
        var original = await DeliveryAsync();
        Assert.Null(original.SupersededByDeliveryId);
        Assert.Equal("Queued", original.Status);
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
        await RequestAsync();
        PasswordResetClaim? claim = claiming ? null : await ClaimAsync();
        await _db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION identity.skip_write() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN RETURN NULL; END';
            """, Token);
        await _db.Database.ExecuteSqlRawAsync(suppressDelivery
            ? """CREATE TRIGGER skip BEFORE UPDATE ON identity."PasswordResetEmailDeliveries" FOR EACH ROW EXECUTE FUNCTION identity.skip_write()"""
            : """CREATE TRIGGER skip BEFORE INSERT OR UPDATE ON identity."PasswordResetEmailDeliveryAttempts" FOR EACH ROW EXECUTE FUNCTION identity.skip_write()""", Token);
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
                DROP TRIGGER IF EXISTS skip ON identity."PasswordResetEmailDeliveries";
                DROP TRIGGER IF EXISTS skip ON identity."PasswordResetEmailDeliveryAttempts";
                """, Token);
        }
    }

    [Fact]
    public async Task FinishReadsTheClockAfterWaitingForTheLock()
    {
        await RequestAsync();
        var claim = await ClaimAsync();
        await using var other = _host.Services.CreateAsyncScope();
        var blocker = other.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await using var transaction = await blocker.Database.BeginTransactionAsync(Token);
        await blocker.Database.ExecuteSqlRawAsync("""SELECT * FROM identity."PasswordResetEmailDeliveries" FOR UPDATE""", Token);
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
            UPDATE identity."PasswordResetEmailDeliveries" SET "LeaseUntil" = clock_timestamp()
            """, Token);
        await transaction.CommitAsync(Token);
        Assert.False(await finish);
        Assert.Equal("Processing", (await DeliveryAsync()).Status);
        Assert.Null(Assert.Single(await AttemptsAsync()).FinishedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SenderCancellationPreservesKnownEvidenceWithIndependentFinalization(bool accepted)
    {
        await RequestAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _sender.Cancel = cancellation;
        _sender.Result = accepted ? EmailSendResult.Accepted : Interrupted;
        using var budget = new IdentityEmailDispatchBudget(cancellation.Token, _options, TimeProvider.System);
        var dispatcher = _scope.ServiceProvider.GetRequiredService<PasswordResetEmailDispatcher>();
        Assert.True(await dispatcher.DispatchNextAsync(budget));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(accepted ? "Sent" : "Queued", (await DeliveryAsync()).Status);
        Assert.Equal(_sender.Result.Acceptance, Assert.Single(await AttemptsAsync()).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZeroRecoveriesStopsAfterFirstInterruption(bool unknown)
    {
        await RequestAsync();
        _options.MaxRecoveries = 0;
        _sender.Result = unknown ? EmailSendResult.Unknown : Interrupted;
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());
        var row = await DeliveryAsync();
        Assert.Equal(unknown ? "Uncertain" : "Failed", row.Status);
        DeliveryAssertions.Closed(row, await AttemptsAsync(), 1);
    }

    [Fact]
    public async Task ExpiredSupersededAttemptClosesWithoutAnotherSubmission()
    {
        await RequestAsync();
        var first = await ClaimAsync();
        await AgeAsync();
        await RequestAsync();
        await ExpireAsync();
        _sender.Result = EmailSendResult.NotAccepted(EmailSendFailure.TemporaryRejection);
        Assert.True(await DispatchAsync());
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());
        Assert.Equal(1, _sender.Calls);
        var rows = await RowsAsync();
        Assert.Equal(first.DeliveryId, rows[0].Id);
        Assert.Equal("Uncertain", rows[0].Status);
        Assert.Equal(rows[1].Id, rows[0].SupersededByDeliveryId);
        Assert.Equal(EmailDeliveryReason.Superseded, rows[0].OutcomeReason);
        Assert.Equal("Failed", rows[1].Status);
        var attempt = Assert.Single(await AttemptsAsync(), a => a.DeliveryId == first.DeliveryId);
        Assert.Equal(EmailDeliveryReason.LeaseExpired, attempt.Reason);
    }

    [Fact]
    public async Task ActivationSkipsOlderUnmarkedBacklog()
    {
        _reset.UseDeliveryLeases = false;
        await RequestAsync();
        await AgeAsync();
        await RequestAsync();
        Assert.All(await RowsAsync(), d => Assert.Null(d.SupersededByDeliveryId));
        _reset.UseDeliveryLeases = true;
        Assert.True(await DispatchAsync());
        Assert.Equal(0, _sender.Calls);
        var rows = await RowsAsync();
        Assert.Equal("Cancelled", rows[0].Status);
        Assert.Equal(rows[1].Id, rows[0].SupersededByDeliveryId);
        Assert.True(await DispatchAsync());
        Assert.Equal(1, _sender.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInterruptionDoesNotExtendTheRequestWindow(bool abandoned)
    {
        await RequestAsync();
        if (abandoned)
        {
            await ClaimAsync();
            await ExpireAsync();
        }
        else
        {
            _sender.Result = Interrupted;
            Assert.True(await DispatchAsync());
        }
        await ExpireRequestAsync();
        Assert.True(await DispatchAsync());
        Assert.False(await DispatchAsync());
        Assert.Equal(abandoned ? 0 : 1, _sender.Calls);
        var row = await DeliveryAsync();
        Assert.Equal(abandoned ? "Uncertain" : "Cancelled", row.Status);
        Assert.Equal(EmailDeliveryReason.RequestExpired, row.OutcomeReason);
        DeliveryAssertions.Closed(row, await AttemptsAsync(), 1);
    }

    [Theory]
    [InlineData(29, "PasswordReset")]
    [InlineData(31, "InvalidResetToken")]
    public async Task TokenExpiresThirtyMinutesFromIssuanceWithoutAnyDelivery(int minutes, string expected)
    {
        var services = _scope.ServiceProvider;
        var options = services.GetRequiredService<IOptions<PasswordResetTokenProviderOptions>>().Value;
        Assert.Equal(TimeSpan.FromMinutes(30), options.TokenLifespan);
        var user = await _db.Users.SingleAsync(Token);
        var users = services.GetRequiredService<UserManager<PlatformUser>>();
        string token = await users.GeneratePasswordResetTokenAsync(user);
        // Identity writes the UTC issuance ticks first. Change only that test timestamp.
        var protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector(options.Name!);
        byte[] payload = protector.Unprotect(Convert.FromBase64String(token));
        BinaryPrimitives.WriteInt64LittleEndian(payload, DateTimeOffset.UtcNow.AddMinutes(-minutes).UtcTicks);
        string aged = Convert.ToBase64String(protector.Protect(payload));
        string encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(aged));
        var result = await services.GetRequiredService<IPasswordResetService>()
            .ResetAsync(new(user.Id, encoded, "Replacement-password8!"), Token);
        Assert.Equal(expected, result.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiagnosticsOmitRecipientLinkStampAndProviderDetails(bool leased)
    {
        _reset.UseDeliveryLeases = leased;
        await RequestAsync();
        _sender.Fail = true;
        Assert.True(await DispatchAsync());
        Assert.Equal("Failed", (await DeliveryAsync()).Status);
        Assert.Equal("Password reset email provider failed (InvalidOperationException).",
            Assert.Single(_diagnostics.Messages));
        Assert.Equal(leased ? 1 : 0, (await AttemptsAsync()).Length);
    }

    private async Task RequestAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPasswordResetService>().RequestAsync(Email, Token);
    }

    private Task ExpireRequestAsync() => _db.Database.ExecuteSqlRawAsync("""
        UPDATE identity."PasswordResetEmailDeliveries" SET "CreatedAt" = clock_timestamp() - interval '30 minutes'
        """, Token);

    private async Task<bool> DispatchAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        IIdentityEmailDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<PasswordResetEmailDispatcher>();
        return await dispatcher.DispatchNextAsync(budget);
    }

    private async Task<PasswordResetClaim> ClaimAsync()
    {
        using var budget = new IdentityEmailDispatchBudget(Token, _options, TimeProvider.System);
        return Assert.IsType<PasswordResetClaim>((await _queue.ClaimAsync(budget)).Claim);
    }

    private Task<PasswordResetEmailDelivery> DeliveryAsync() => _db.PasswordResetEmailDeliveries.AsNoTracking().SingleAsync(Token);
    private Task<PasswordResetEmailDelivery[]> RowsAsync() =>
        _db.PasswordResetEmailDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ToArrayAsync(Token);
    private Task<PasswordResetEmailDeliveryAttempt[]> AttemptsAsync() =>
        _db.PasswordResetEmailDeliveryAttempts.AsNoTracking().OrderBy(a => a.AttemptNumber).ToArrayAsync(Token);

    private Task AgeAsync() => _db.PasswordResetEmailDeliveries
        .ExecuteUpdateAsync(set => set.SetProperty(d => d.CreatedAt, d => d.CreatedAt.AddMinutes(-2)), Token);

    private Task ExpireAsync() => _db.Database.ExecuteSqlRawAsync("""
        UPDATE identity."PasswordResetEmailDeliveries" SET "LeaseUntil" = clock_timestamp() WHERE "Status" = 'Processing'
        """, Token);

    public sealed class Postgres : IAsyncLifetime
    {
        public PostgreSqlContainer Database { get; } = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
        public async ValueTask InitializeAsync() => await Database.StartAsync(TestContext.Current.CancellationToken);
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class Diagnostics : ILogger<PasswordResetEmailDispatcher>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception) + exception);
    }

    private sealed class Sender : IPasswordResetEmailSender
    {
        public int Calls { get; private set; }
        public EmailSendResult Result { get; set; } = EmailSendResult.Accepted;
        public bool Pause { get; set; }
        public bool Fail { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EmailSendResult> SendPasswordResetAsync(string recipient, string link, CancellationToken cancellationToken)
        {
            Calls++;
            if (Cancel is not null)
            {
                Cancel.Cancel();
                throw new EmailSendCanceledException(Result, cancellationToken);
            }
            if (Fail)
            {
                throw new InvalidOperationException($"Synthetic provider detail: {recipient} {link}");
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
