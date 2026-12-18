using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;
using ChessRealms.Platform.MigrationWorker;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Npgsql;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class EmailDeliverySchemaTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
    private readonly PlatformUser _user = new();
    private readonly DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private IdentityDbContext _database = null!;
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync(Cancellation);
        _database = new(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), options =>
                options.MigrationsHistoryTable("__EFMigrationsHistory", IdentityDbContext.Schema)).Options);
        await _database.Database.MigrateAsync("20261121171707_PasswordResetEmailDeliveries", Cancellation);
        _database.Users.Add(_user);
        await _database.SaveChangesAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task MigrationWorkerPreservesOldRowsAndAcceptsLegacyWritesDuringRollout()
    {
        DateTimeOffset cutoff = _now.AddDays(-7);
        Guid completed = await LegacyInsertAsync("Failed", cutoff.AddMinutes(-2), "ProviderFailure");
        Guid backlog = await LegacyInsertAsync("Queued", cutoff.AddMinutes(-1));
        Guid pending = await LegacyInsertAsync("Queued", cutoff.AddDays(-1));

        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration["ConnectionStrings:platform"] = _postgres.GetConnectionString();
        builder.AddInfrastructure();
        builder.Services.AddSingleton<MigrationService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<MigrationService>());
        using IHost worker = builder.Build();
        var migration = worker.Services.GetRequiredService<MigrationService>();
        await worker.StartAsync(Cancellation);
        await worker.WaitForShutdownAsync(Cancellation);
        Assert.Equal(0, migration.ExitCode);
        Assert.Empty(await _database.Database.GetPendingMigrationsAsync(Cancellation));

        await AssertLegacyAsync(backlog, "Queued");
        await AssertLegacyAsync(completed, "Failed", "ProviderFailure");
        Guid inserted = await LegacyInsertAsync("Queued", cutoff);
        await AssertLegacyAsync(inserted, "Queued");
        foreach (Guid id in new[] { backlog, inserted })
        {
            await _database.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE identity."EmailConfirmationDeliveries" SET "Status" = 'Sent' WHERE "Id" = {id};
                UPDATE identity."PasswordResetEmailDeliveries" SET "Status" = 'Sent' WHERE "Id" = {id};
                """, Cancellation);
            await AssertLegacyAsync(id, "Sent");
        }
        Assert.Empty(await _database.EmailConfirmationDeliveryAttempts.ToArrayAsync(Cancellation));
        Assert.Empty(await _database.PasswordResetEmailDeliveryAttempts.ToArrayAsync(Cancellation));

        Guid recent = await LegacyInsertAsync("Sent", cutoff.AddDays(-1));
        await _database.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE identity."EmailConfirmationDeliveries" SET "ProcessedAt" = {_now} WHERE "Id" = {recent};
            UPDATE identity."PasswordResetEmailDeliveries" SET "ProcessedAt" = {_now} WHERE "Id" = {recent};
            """, Cancellation);
        var cleanup = new IdentityEmailCleanup(_database, new FixedClock(_now), Options.Create(new IdentityEmailCleanupOptions()));
        await cleanup.RunBatchAsync(Cancellation);
        Guid[] expected = [pending, inserted, recent];
        Assert.Equivalent(expected, await _database.EmailConfirmationDeliveries.Select(d => d.Id).ToArrayAsync(Cancellation), strict: true);
        Assert.Equivalent(expected, await _database.PasswordResetEmailDeliveries.Select(d => d.Id).ToArrayAsync(Cancellation), strict: true);
    }

    private async Task<Guid> LegacyInsertAsync(string status, DateTimeOffset createdAt, string? failureCode = null)
    {
        Guid id = Guid.NewGuid();
        await _database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO identity."EmailConfirmationDeliveries" ("Id", "UserId", "CreatedAt", "Status", "FailureCode")
            VALUES ({id}, {_user.Id}, {createdAt}, {status}, {failureCode});
            INSERT INTO identity."PasswordResetEmailDeliveries" ("Id", "UserId", "CreatedAt", "Status", "SecurityStamp")
            VALUES ({id}, {_user.Id}, {createdAt}, {status}, 'original-stamp');
            """, Cancellation);
        return id;
    }

    private async Task AssertLegacyAsync(Guid id, string status, string? failureCode = null)
    {
        var confirmation = await _database.EmailConfirmationDeliveries.AsNoTracking().SingleAsync(d => d.Id == id, Cancellation);
        var reset = await _database.PasswordResetEmailDeliveries.AsNoTracking().SingleAsync(d => d.Id == id, Cancellation);
        Assert.Equal(failureCode, confirmation.FailureCode);
        Assert.Equal("original-stamp", reset.SecurityStamp);
        foreach (EmailDelivery delivery in new EmailDelivery[] { confirmation, reset })
        {
            Assert.Equal(status, delivery.Status);
            Assert.Equal(0, delivery.AttemptCount);
            Assert.Null(delivery.LeaseUntil);
            Assert.Null(delivery.AvailableAt);
            Assert.Null(delivery.ProcessedAt);
            Assert.Null(delivery.SupersededByDeliveryId);
            Assert.Null(delivery.OutcomeReason);
        }
    }

    [Fact]
    public async Task QueuesEnforceIndependentAttemptHistoriesAndMonotonicCounters()
    {
        await _database.Database.MigrateAsync(Cancellation);
        Guid id = await LegacyInsertAsync("Queued", _now);
        await AssertHistoryAsync<ConfirmationEmailDelivery, ConfirmationEmailDeliveryAttempt>(id);
        await AssertHistoryAsync<PasswordResetEmailDelivery, PasswordResetEmailDeliveryAttempt>(id);
    }

    private async Task AssertHistoryAsync<TDelivery, TAttempt>(Guid id)
        where TDelivery : EmailDelivery
        where TAttempt : EmailDeliveryAttempt, new()
    {
        DbSet<TAttempt> attempts = _database.Set<TAttempt>();
        TDelivery delivery = await _database.Set<TDelivery>().SingleAsync(d => d.Id == id, Cancellation);
        delivery.AttemptCount = 1;
        delivery.Status = "Processing";
        delivery.LeaseUntil = _now.AddMinutes(1);
        attempts.Add(new TAttempt { DeliveryId = id, AttemptNumber = 1, StartedAt = _now });
        await _database.SaveChangesAsync(Cancellation);
        attempts.Add(new TAttempt { DeliveryId = id, AttemptNumber = 2, StartedAt = _now });
        await AssertRejectedAsync(PostgresErrorCodes.UniqueViolation);

        TAttempt first = await attempts.SingleAsync(Cancellation);
        first.FinishedAt = _now.AddMinutes(2);
        first.Outcome = EmailAcceptance.Unknown;
        first.Reason = EmailDeliveryReason.LeaseExpired;
        await _database.SaveChangesAsync(Cancellation);
        _database.ChangeTracker.Clear();
        attempts.Add(new TAttempt { DeliveryId = id, AttemptNumber = 1, StartedAt = _now });
        await AssertRejectedAsync(PostgresErrorCodes.UniqueViolation);
        attempts.Add(new TAttempt { DeliveryId = Guid.NewGuid(), AttemptNumber = 1, StartedAt = _now });
        await AssertRejectedAsync(PostgresErrorCodes.ForeignKeyViolation);

        delivery = await _database.Set<TDelivery>().SingleAsync(Cancellation);
        delivery.AttemptCount = 2;
        delivery.LeaseUntil = _now.AddMinutes(3);
        attempts.Add(new TAttempt { DeliveryId = id, AttemptNumber = 2, StartedAt = _now.AddMinutes(2) });
        await _database.SaveChangesAsync(Cancellation);
        delivery.AttemptCount = 1;
        await AssertRejectedAsync(PostgresErrorCodes.CheckViolation);
        Assert.Equal(2, await _database.Set<TDelivery>().Select(d => d.AttemptCount).SingleAsync(Cancellation));
        first = await attempts.SingleAsync(a => a.AttemptNumber == 1, Cancellation);
        Assert.Equal(EmailDeliveryReason.LeaseExpired, first.Reason);
        first.Reason = (EmailDeliveryReason)999;
        await AssertRejectedAsync(PostgresErrorCodes.CheckViolation);
        delivery = await _database.Set<TDelivery>().SingleAsync(Cancellation);
        delivery.OutcomeReason = (EmailDeliveryReason)999;
        await AssertRejectedAsync(PostgresErrorCodes.CheckViolation);
    }

    private async Task AssertRejectedAsync(string sqlState)
    {
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => _database.SaveChangesAsync(Cancellation));
        Assert.Equal(sqlState, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        _database.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletingEitherDeliveryFirstOnlyCascadesToItsOwnAttempts(bool replacementFirst)
    {
        await _database.Database.MigrateAsync(Cancellation);
        Guid older = await LegacyInsertAsync("Cancelled", _now.AddMinutes(-1));
        Guid newer = await LegacyInsertAsync("Sent", _now);
        await AssertDeletionAsync<ConfirmationEmailDelivery, ConfirmationEmailDeliveryAttempt>(older, newer, replacementFirst);
        Assert.Equal(2, await _database.PasswordResetEmailDeliveries.CountAsync(Cancellation));
        await AssertDeletionAsync<PasswordResetEmailDelivery, PasswordResetEmailDeliveryAttempt>(older, newer, replacementFirst);
    }

    private async Task AssertDeletionAsync<TDelivery, TAttempt>(Guid older, Guid newer, bool replacementFirst)
        where TDelivery : EmailDelivery
        where TAttempt : EmailDeliveryAttempt, new()
    {
        DbSet<TDelivery> deliveries = _database.Set<TDelivery>();
        DbSet<TAttempt> attempts = _database.Set<TAttempt>();
        foreach (TDelivery delivery in await deliveries.ToArrayAsync(Cancellation))
        {
            delivery.AttemptCount = 1;
            delivery.ProcessedAt = _now;
            if (delivery.Id == older)
            {
                delivery.SupersededByDeliveryId = newer;
                delivery.OutcomeReason = EmailDeliveryReason.Superseded;
            }
            attempts.Add(new TAttempt
            {
                DeliveryId = delivery.Id, AttemptNumber = 1, StartedAt = delivery.CreatedAt, FinishedAt = _now,
                Outcome = delivery.Id == older ? EmailAcceptance.NotAccepted : EmailAcceptance.Accepted
            });
        }
        await _database.SaveChangesAsync(Cancellation);
        _database.ChangeTracker.Clear();
        Guid first = replacementFirst ? newer : older;
        Guid remaining = replacementFirst ? older : newer;
        await deliveries.Where(d => d.Id == first).ExecuteDeleteAsync(Cancellation);
        Assert.Equal(remaining, (await attempts.SingleAsync(Cancellation)).DeliveryId);
        TDelivery survivor = await deliveries.SingleAsync(Cancellation);
        Assert.Equal(remaining, survivor.Id);
        Assert.Equal(replacementFirst ? newer : (Guid?)null, survivor.SupersededByDeliveryId);
        await deliveries.ExecuteDeleteAsync(Cancellation);
        Assert.Empty(await attempts.ToArrayAsync(Cancellation));
    }

    [Fact]
    public async Task BothQueuesHaveAvailabilityAndRetentionExpressionIndexes()
    {
        await _database.Database.MigrateAsync(Cancellation);
        await _database.Database.OpenConnectionAsync(Cancellation);
        // Let PostgreSQL normalize the expected predicates, including casts and IN lists.
        await _database.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE expected_delivery (LIKE identity."EmailConfirmationDeliveries");
            CREATE INDEX ON expected_delivery (COALESCE("AvailableAt", "CreatedAt"), "Id")
                WHERE "Status" = 'Queued';
            CREATE INDEX ON expected_delivery (COALESCE("ProcessedAt", "CreatedAt"), "Id")
                WHERE "Status" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain');
            """, Cancellation);

        string[] expected = await ReadExpressionIndexesAsync("pg_temp.expected_delivery");
        Assert.Equal(2, expected.Length);
        foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
        {
            string[] actual = await ReadExpressionIndexesAsync($"identity.\"{table}\"");
            foreach (string definition in expected)
            {
                Assert.Contains(definition, actual);
            }
        }
    }

    private Task<string[]> ReadExpressionIndexesAsync(string table) =>
        _database.Database.SqlQuery<string>($"""
            SELECT format('%s, %s WHERE %s', pg_get_indexdef(i.indexrelid, 1, true),
                pg_get_indexdef(i.indexrelid, 2, true), pg_get_expr(i.indpred, i.indrelid, true))
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            JOIN pg_am am ON am.oid = c.relam
            WHERE i.indrelid = to_regclass({table}) AND i.indisvalid AND am.amname = 'btree'
              AND i.indnkeyatts = 2 AND i.indexprs IS NOT NULL AND i.indpred IS NOT NULL
            """).ToArrayAsync(Cancellation);

    [Fact]
    public async Task BacklogQueriesOrderByEffectiveTimeThenId()
    {
        await _database.Database.MigrateAsync(Cancellation);
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync(Cancellation);
        foreach (string table in new[] { "EmailConfirmationDeliveries", "PasswordResetEmailDeliveries" })
        {
            bool reset = table == "PasswordResetEmailDeliveries";
            // Each block has tied times. The oldest requests were requeued or completed recently.
            await using var seed = new NpgsqlCommand($"""
                INSERT INTO identity."{table}" ("Id", "UserId", "Status", "CreatedAt", "AvailableAt",
                    "LeaseUntil", "ProcessedAt", "AttemptCount"{(reset ? ", \"SecurityStamp\"" : "")})
                SELECT lpad(n::text, 32, '0')::uuid, @userId,
                    CASE WHEN kind < 4 THEN 'Queued' WHEN kind < 6 THEN 'Processing' ELSE 'Sent' END,
                    CASE WHEN kind < 2 THEN t - interval '10 days' WHEN kind < 6 THEN t - interval '1 day'
                        ELSE t - interval '9 days' END,
                    CASE WHEN kind < 2 THEN t - interval '1 hour' END,
                    CASE WHEN kind IN (4, 5) THEN t - interval '30 minutes' END,
                    CASE WHEN kind >= 8 THEN t - interval '1 day' END,
                    CASE WHEN kind IN (2, 3, 6, 7) THEN 0 ELSE 1 END{(reset ? ", 'test-stamp'" : "")}
                FROM (SELECT n, n % 10 AS kind, now() + (n / 10) * interval '1 second' AS t
                      FROM generate_series(0, 49999) AS n) AS backlog
                ORDER BY n DESC;
                ANALYZE identity."{table}";
                """, connection);
            seed.Parameters.AddWithValue("userId", _user.Id);
            await seed.ExecuteNonQueryAsync(Cancellation);

            await CheckPlanAsync(connection, table, "\"Status\" = 'Queued'",
                "COALESCE(\"AvailableAt\", \"CreatedAt\")", "<= now()", 2);
            await CheckPlanAsync(connection, table, "\"Status\" = 'Processing'", "\"LeaseUntil\"", "<= now()", 4);
            await CheckPlanAsync(connection, table, "\"Status\" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')",
                "COALESCE(\"ProcessedAt\", \"CreatedAt\")", "< now() - interval '7 days'", 6);
        }
    }

    private async Task CheckPlanAsync(NpgsqlConnection connection, string table, string predicate, string time,
        string cutoff, int first)
    {
        string query = $"""
            SELECT "Id" FROM identity."{table}" WHERE {predicate} AND {time} {cutoff}
            ORDER BY {time}, "Id" LIMIT 2 FOR UPDATE SKIP LOCKED
            """;
        // Keep the optimizer free to change plans. Capture its choice for migration review.
        await using var command = new NpgsqlCommand($"EXPLAIN (ANALYZE, BUFFERS) {query}; {query}", connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(Cancellation);
        while (await reader.ReadAsync(Cancellation))
        {
            output.WriteLine(reader.GetString(0));
        }
        Assert.True(await reader.NextResultAsync(Cancellation));
        foreach (int n in new[] { first, first + 1 })
        {
            Assert.True(await reader.ReadAsync(Cancellation));
            Assert.Equal(Guid.Parse($"{n:D32}"), reader.GetGuid(0));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
