using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

internal sealed record ConfirmationClaim(Guid DeliveryId, Guid UserId, int AttemptNumber, DateTimeOffset LeaseUntil)
{
    public bool Owns(ConfirmationEmailDelivery delivery, DateTimeOffset now) =>
        delivery.Id == DeliveryId && delivery.Status == "Processing" && delivery.AttemptCount == AttemptNumber
        && now < LeaseUntil && now < delivery.LeaseUntil;
}

internal sealed class ConfirmationEmailQueue(IdentityDbContext database)
{
    // Wait for a concurrent claim or finish. A running owner can still record its result.
    public async Task SupersedeAsync(ConfirmationEmailDelivery replacement, CancellationToken cancellationToken)
    {
        var outstanding = await database.EmailConfirmationDeliveries.FromSqlInterpolated($"""
            SELECT * FROM identity."EmailConfirmationDeliveries"
            WHERE "UserId" = {replacement.UserId} AND "Status" IN ('Queued', 'Processing')
                AND "SupersededByDeliveryId" IS NULL
            ORDER BY "Id" FOR UPDATE
            """).AsNoTracking().ToListAsync(cancellationToken);

        foreach (var older in outstanding)
        {
            older.SupersededByDeliveryId = replacement.Id;
            if (older.Status == "Queued")
            {
                await CompleteAsync(older, EmailDeliveryReason.Superseded, await NowAsync(cancellationToken), cancellationToken);
            }
            await SaveAsync(older, cancellationToken);
        }
    }

    public async Task<(bool Handled, ConfirmationClaim? Claim)> ClaimAsync(
        IdentityEmailDispatchBudget budget)
    {
        CancellationToken token = budget.AttemptToken;
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var delivery = await database.EmailConfirmationDeliveries.FromSqlRaw("""
            SELECT * FROM identity."EmailConfirmationDeliveries"
            WHERE ("Status" = 'Queued' AND COALESCE("AvailableAt", "CreatedAt") <= statement_timestamp())
               OR ("Status" = 'Processing' AND "LeaseUntil" <= statement_timestamp())
            ORDER BY CASE WHEN "Status" = 'Processing' THEN "LeaseUntil"
                          ELSE COALESCE("AvailableAt", "CreatedAt") END, "Id"
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).AsNoTracking().SingleOrDefaultAsync(token);
        if (delivery is null)
        {
            return (false, null);
        }

        DateTimeOffset now = await NowAsync(token);
        if (delivery.Status == "Processing")
        {
            await CloseAttemptAsync(delivery, now, EmailAcceptance.Unknown, EmailDeliveryReason.LeaseExpired, token);
        }

        // An existing backlog can predate the replacement marker.
        if (delivery.AttemptCount == 0 && delivery.SupersededByDeliveryId is null)
        {
            delivery.SupersededByDeliveryId = await database.EmailConfirmationDeliveries
                .Where(d => d.UserId == delivery.UserId && d.CreatedAt > delivery.CreatedAt)
                .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(token);
        }

        ConfirmationClaim? claim = null;
        EmailDeliveryReason? obsolete = await ObsoleteReasonAsync(delivery, token);
        if (obsolete is not null || delivery.AttemptCount > budget.MaxRecoveries)
        {
            var interruption = delivery.Status == "Processing"
                ? EmailDeliveryReason.LeaseExpired : EmailDeliveryReason.TransportInterrupted;
            await CompleteAsync(delivery, obsolete ?? interruption, now, token);
        }
        else
        {
            delivery.Status = "Processing";
            delivery.AvailableAt = null;
            delivery.LeaseUntil = now + budget.LeaseDuration;
            delivery.AttemptCount++;
            claim = new(delivery.Id, delivery.UserId, delivery.AttemptCount, delivery.LeaseUntil.Value);
            RequireOne(await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity."EmailConfirmationDeliveryAttempts" ("DeliveryId", "AttemptNumber", "StartedAt")
                VALUES ({delivery.Id}, {delivery.AttemptCount}, {now})
                """, token));
        }
        await SaveAsync(delivery, token);
        await transaction.CommitAsync(token);
        return (true, claim);
    }

    public async Task<bool> CanSendAsync(ConfirmationClaim claim, TimeSpan reserve, CancellationToken token)
    {
        return await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM identity."EmailConfirmationDeliveries" d
                JOIN identity."AspNetUsers" u ON u."Id" = d."UserId"
                WHERE d."Id" = {claim.DeliveryId} AND d."Status" = 'Processing'
                    AND d."AttemptCount" = {claim.AttemptNumber}
                    AND d."SupersededByDeliveryId" IS NULL AND NOT u."EmailConfirmed"
                    AND d."LeaseUntil" IS NOT NULL
                    AND LEAST(d."LeaseUntil", {claim.LeaseUntil}) > clock_timestamp() + {reserve}
            ) AS "Value"
            """).SingleAsync(token);
    }

    public async Task<bool> FinishAsync(ConfirmationClaim claim, EmailSendResult? result,
        IdentityEmailDispatchBudget budget)
    {
        CancellationToken token = budget.GetFinalizationToken(claim.LeaseUntil);
        if (token.IsCancellationRequested)
        {
            return false;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var delivery = await database.EmailConfirmationDeliveries.FromSqlInterpolated($"""
            SELECT * FROM identity."EmailConfirmationDeliveries" WHERE "Id" = {claim.DeliveryId} FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(token);
        // Transaction and statement timestamps can both precede a wait on the row lock.
        DateTimeOffset now = await NowAsync(token);
        if (delivery is null || !claim.Owns(delivery, now))
        {
            return false;
        }

        // No submission started when preparation was interrupted or the last check failed.
        bool skipped = result is null;
        result ??= EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted);
        EmailDeliveryReason? obsolete = result.CanRecover ? await ObsoleteReasonAsync(delivery, token) : null;
        EmailDeliveryReason? reason = skipped && obsolete is not null ? obsolete
            : result.Failure is { } failure ? Enum.Parse<EmailDeliveryReason>(failure.ToString()) : null;
        await CloseAttemptAsync(delivery, now, result.Acceptance, reason, token);
        if (result.CanRecover && obsolete is null && delivery.AttemptCount <= budget.MaxRecoveries)
        {
            delivery.Status = "Queued";
            delivery.AvailableAt = now;
            delivery.LeaseUntil = null;
        }
        else
        {
            await CompleteAsync(delivery, obsolete ?? reason, now, token);
        }
        await SaveAsync(delivery, token);
        await transaction.CommitAsync(token);
        return true;
    }

    private Task<DateTimeOffset> NowAsync(CancellationToken token) =>
        database.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(token);

    private async Task<EmailDeliveryReason?> ObsoleteReasonAsync(ConfirmationEmailDelivery delivery, CancellationToken token)
    {
        if (delivery.SupersededByDeliveryId is not null)
        {
            return EmailDeliveryReason.Superseded;
        }
        bool confirmed = await database.Users.Where(u => u.Id == delivery.UserId)
            .Select(u => u.EmailConfirmed).SingleAsync(token);
        return confirmed ? EmailDeliveryReason.AlreadyConfirmed : null;
    }

    private async Task CloseAttemptAsync(ConfirmationEmailDelivery delivery, DateTimeOffset now,
        EmailAcceptance outcome, EmailDeliveryReason? reason, CancellationToken token)
    {
        RequireOne(await database.EmailConfirmationDeliveryAttempts
            .Where(a => a.DeliveryId == delivery.Id && a.AttemptNumber == delivery.AttemptCount && a.FinishedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.FinishedAt, now)
                .SetProperty(a => a.Outcome, outcome).SetProperty(a => a.Reason, reason), token));
    }

    private async Task CompleteAsync(ConfirmationEmailDelivery delivery, EmailDeliveryReason? reason,
        DateTimeOffset now, CancellationToken token)
    {
        var outcomes = await database.EmailConfirmationDeliveryAttempts.Where(a => a.DeliveryId == delivery.Id)
            .Select(a => a.Outcome).Distinct().ToListAsync(token);
        delivery.Status = outcomes.Contains(EmailAcceptance.Accepted) ? "Sent"
            : outcomes.Contains(EmailAcceptance.Unknown) ? "Uncertain"
            : reason is EmailDeliveryReason.Superseded or EmailDeliveryReason.AlreadyConfirmed ? "Cancelled"
            : "Failed";
        delivery.OutcomeReason = delivery.Status == "Sent" ? null : reason;
        delivery.FailureCode = delivery.Status == "Failed"
            ? reason == EmailDeliveryReason.ProviderNotConfigured ? "ProviderNotConfigured" : "ProviderFailure"
            : null;
        delivery.ProcessedAt = now;
        delivery.AvailableAt = null;
        delivery.LeaseUntil = null;
    }

    // All callers hold the delivery lock. Keep the claim snapshot independent of EF's identity map.
    private async Task SaveAsync(ConfirmationEmailDelivery delivery, CancellationToken token)
    {
        RequireOne(await database.EmailConfirmationDeliveries.Where(d => d.Id == delivery.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.Status, delivery.Status)
                .SetProperty(d => d.AttemptCount, delivery.AttemptCount)
                .SetProperty(d => d.LeaseUntil, delivery.LeaseUntil)
                .SetProperty(d => d.AvailableAt, delivery.AvailableAt)
                .SetProperty(d => d.ProcessedAt, delivery.ProcessedAt)
                .SetProperty(d => d.OutcomeReason, delivery.OutcomeReason)
                .SetProperty(d => d.FailureCode, delivery.FailureCode)
                .SetProperty(d => d.SupersededByDeliveryId, delivery.SupersededByDeliveryId), token));
    }

    private static void RequireOne(int rows)
    {
        if (rows != 1)
        {
            throw new DbUpdateConcurrencyException("Expected one confirmation delivery or attempt.");
        }
    }
}
