using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Npgsql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed partial class MailpitEmailPipelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompareLeaseRecoveryWithRepeatingOnlyARolledBackFinish(bool repeatFinish)
    {
        // Drive the queues explicitly. No background consumer can race the failure injection.
        await InitializeHostAsync();
        await using var scope = _host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<IdentityDbContext>();
        await EnqueueBothAsync(db);
        using var confirmationBudget = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
        using var resetBudget = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
        var options = services.GetRequiredService<IOptions<PasswordResetOptions>>().Value;
        var confirmations = new ConfirmationEmailQueue(db);
        var resets = new PasswordResetEmailQueue(db, options);
        var confirmation = Assert.IsType<ConfirmationClaim>((await confirmations.ClaimAsync(confirmationBudget)).Claim);
        var reset = Assert.IsType<PasswordResetClaim>((await resets.ClaimAsync(resetBudget)).Claim);

        Assert.True(await confirmations.CanSendAsync(confirmation, confirmationBudget.FinalizeTimeout, Cancellation));
        var confirmationResult = await services.GetRequiredService<IConfirmationEmailSender>().SendAsync(
            new(confirmation.DeliveryId, ConfirmationAddress, "https://example.test/confirm"), Cancellation);
        var recipient = await db.Users.AsNoTracking().SingleAsync(u => u.Id == reset.UserId, Cancellation);
        Assert.True(await resets.CanSendAsync(reset, recipient, resetBudget.FinalizeTimeout, Cancellation));
        var resetResult = await services.GetRequiredService<IPasswordResetEmailSender>().SendPasswordResetAsync(
            ResetAddress, "https://example.test/reset", Cancellation);
        Assert.Equal(EmailAcceptance.Accepted, confirmationResult.Acceptance);
        Assert.Equal(EmailAcceptance.Accepted, resetResult.Acceptance);

        // The trigger injects a server error on the delivery write after the attempt update.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION identity.abort_finish() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'injected abort' USING ERRCODE = TG_ARGV[0];
            END $$;
            CREATE TRIGGER abort_finish BEFORE UPDATE ON identity."EmailConfirmationDeliveries"
                FOR EACH ROW EXECUTE FUNCTION identity.abort_finish('40001');
            CREATE TRIGGER abort_finish BEFORE UPDATE ON identity."PasswordResetEmailDeliveries"
                FOR EACH ROW EXECUTE FUNCTION identity.abort_finish('40P01');
            """, Cancellation);
        await AssertAbortAsync(() => confirmations.FinishAsync(confirmation, confirmationResult, confirmationBudget),
            PostgresErrorCodes.SerializationFailure);
        await AssertAbortAsync(() => resets.FinishAsync(reset, resetResult, resetBudget), PostgresErrorCodes.DeadlockDetected);
        await db.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER abort_finish ON identity."EmailConfirmationDeliveries";
            DROP TRIGGER abort_finish ON identity."PasswordResetEmailDeliveries";
            """, Cancellation);

        await using var next = _host.Services.CreateAsyncScope();
        var fresh = next.ServiceProvider.GetRequiredService<IdentityDbContext>();
        DeliveryAssertions.Owns(await fresh.EmailConfirmationDeliveries.AsNoTracking().SingleAsync(Cancellation),
            await fresh.EmailConfirmationDeliveryAttempts.AsNoTracking().SingleAsync(Cancellation), confirmation.DeliveryId, 1);
        DeliveryAssertions.Owns(await fresh.PasswordResetEmailDeliveries.AsNoTracking().SingleAsync(Cancellation),
            await fresh.PasswordResetEmailDeliveryAttempts.AsNoTracking().SingleAsync(Cancellation), reset.DeliveryId, 1);
        if (repeatFinish)
        {
            // Experimental path. Reuse the result, owner and original finalization deadline.
            Assert.True(await new ConfirmationEmailQueue(fresh).FinishAsync(confirmation, confirmationResult, confirmationBudget));
            Assert.True(await new PasswordResetEmailQueue(fresh, options).FinishAsync(reset, resetResult, resetBudget));
        }
        await ExpireBothAsync(fresh);
        var confirmationWorker = next.ServiceProvider.GetRequiredService<ConfirmationEmailDispatcher>();
        var resetWorker = next.ServiceProvider.GetRequiredService<PasswordResetEmailDispatcher>();
        using var recoveryBudget = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
        Assert.Equal(!repeatFinish, await confirmationWorker.DispatchNextAsync(Cancellation));
        Assert.Equal(!repeatFinish, await resetWorker.DispatchNextAsync(recoveryBudget));

        int expected = repeatFinish ? 1 : 2;
        Assert.Equal(expected, (await WaitForMessagesAsync(ConfirmationAddress, expected)).Length);
        Assert.Equal(expected, (await WaitForMessagesAsync(ResetAddress, expected)).Length);
        var confirmationRow = await fresh.EmailConfirmationDeliveries.SingleAsync(Cancellation);
        var resetRow = await fresh.PasswordResetEmailDeliveries.SingleAsync(Cancellation);
        Assert.Equal("Sent", confirmationRow.Status);
        Assert.Equal("Sent", resetRow.Status);
        DeliveryAssertions.Closed(confirmationRow,
            await fresh.EmailConfirmationDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation), expected);
        DeliveryAssertions.Closed(resetRow,
            await fresh.PasswordResetEmailDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation), expected);
    }

    private static async Task AssertAbortAsync(Func<Task<bool>> finish, string sqlState)
    {
        var failure = await Assert.ThrowsAsync<PostgresException>(finish);
        Assert.Equal(sqlState, failure.SqlState);
    }
}
