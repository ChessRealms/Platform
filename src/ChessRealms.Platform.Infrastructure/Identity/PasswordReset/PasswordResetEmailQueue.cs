using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.EntityFrameworkCore;

namespace ChessRealms.Platform.Infrastructure.Identity.PasswordReset;

internal sealed record PasswordResetClaim(Guid DeliveryId, Guid UserId, int AttemptNumber, DateTimeOffset LeaseUntil)
{
    public bool Owns(PasswordResetEmailDelivery delivery, DateTimeOffset now) =>
        delivery.Id == DeliveryId && delivery.Status == "Processing" && delivery.AttemptCount == AttemptNumber
        && now < LeaseUntil && now < delivery.LeaseUntil;
}

internal sealed class PasswordResetEmailQueue(IdentityDbContext database, PasswordResetOptions options)
{
    // Wait for a concurrent claim or finish. A running owner can still record its result.
    public async Task SupersedeAsync(PasswordResetEmailDelivery replacement, CancellationToken cancellationToken)
    {
        var outstanding = await database.PasswordResetEmailDeliveries.FromSqlInterpolated($"""
            SELECT * FROM identity."PasswordResetEmailDeliveries"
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

    public async Task<(bool Handled, PasswordResetClaim? Claim)> ClaimAsync(
        IdentityEmailDispatchBudget budget)
    {
        CancellationToken token = budget.AttemptToken;
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var delivery = await database.PasswordResetEmailDeliveries.FromSqlRaw("""
            SELECT * FROM identity."PasswordResetEmailDeliveries"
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
            delivery.SupersededByDeliveryId = await database.PasswordResetEmailDeliveries
                .Where(d => d.UserId == delivery.UserId && d.CreatedAt > delivery.CreatedAt)
                .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(token);
        }

        PasswordResetClaim? claim = null;
        EmailDeliveryReason? obsolete = await ObsoleteReasonAsync(delivery, now, token);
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
                INSERT INTO identity."PasswordResetEmailDeliveryAttempts" ("DeliveryId", "AttemptNumber", "StartedAt")
                VALUES ({delivery.Id}, {delivery.AttemptCount}, {now})
                """, token));
        }
        await SaveAsync(delivery, token);
        await transaction.CommitAsync(token);
        return (true, claim);
    }

    public async Task<bool> CanSendAsync(PasswordResetClaim claim, PlatformUser recipient, TimeSpan reserve,
        CancellationToken token)
    {
        // Read both rows again after token generation. The token and address must still match.
        var current = await (from delivery in database.PasswordResetEmailDeliveries.AsNoTracking()
                             join user in database.Users.AsNoTracking() on delivery.UserId equals user.Id
                             where delivery.Id == claim.DeliveryId
                             select new { Delivery = delivery, User = user }).SingleOrDefaultAsync(token);
        if (current is null)
        {
            return false;
        }

        DateTimeOffset now = await NowAsync(token);
        return claim.Owns(current.Delivery, now + reserve)
            && current.User.Id == recipient.Id && current.User.Email == recipient.Email
            && current.User.SecurityStamp == recipient.SecurityStamp
            && ObsoleteReason(current.Delivery, current.User, now) is null;
    }

    public async Task<bool> FinishAsync(PasswordResetClaim claim, EmailSendResult? result,
        IdentityEmailDispatchBudget budget)
    {
        CancellationToken token = budget.GetFinalizationToken(claim.LeaseUntil);
        if (token.IsCancellationRequested)
        {
            return false;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var delivery = await database.PasswordResetEmailDeliveries.FromSqlInterpolated($"""
            SELECT * FROM identity."PasswordResetEmailDeliveries" WHERE "Id" = {claim.DeliveryId} FOR UPDATE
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
        EmailDeliveryReason? obsolete = result.CanRecover ? await ObsoleteReasonAsync(delivery, now, token) : null;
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

    private async Task<EmailDeliveryReason?> ObsoleteReasonAsync(PasswordResetEmailDelivery delivery,
        DateTimeOffset now, CancellationToken token)
    {
        var user = await database.Users.AsNoTracking().SingleAsync(u => u.Id == delivery.UserId, token);
        return ObsoleteReason(delivery, user, now);
    }

    private EmailDeliveryReason? ObsoleteReason(PasswordResetEmailDelivery delivery, PlatformUser user, DateTimeOffset now)
    {
        if (delivery.SupersededByDeliveryId is not null)
        {
            return EmailDeliveryReason.Superseded;
        }
        if (delivery.CreatedAt <= now - PasswordResetOptions.RequestLifetime)
        {
            return EmailDeliveryReason.RequestExpired;
        }
        return options.ResetUrl is null || !user.EmailConfirmed || string.IsNullOrEmpty(user.Email)
            || user.SecurityStamp != delivery.SecurityStamp ? EmailDeliveryReason.Ineligible : null;
    }

    private async Task CloseAttemptAsync(PasswordResetEmailDelivery delivery, DateTimeOffset now,
        EmailAcceptance outcome, EmailDeliveryReason? reason, CancellationToken token)
    {
        RequireOne(await database.PasswordResetEmailDeliveryAttempts
            .Where(a => a.DeliveryId == delivery.Id && a.AttemptNumber == delivery.AttemptCount && a.FinishedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.FinishedAt, now)
                .SetProperty(a => a.Outcome, outcome).SetProperty(a => a.Reason, reason), token));
    }

    private async Task CompleteAsync(PasswordResetEmailDelivery delivery, EmailDeliveryReason? reason,
        DateTimeOffset now, CancellationToken token)
    {
        var outcomes = await database.PasswordResetEmailDeliveryAttempts.Where(a => a.DeliveryId == delivery.Id)
            .Select(a => a.Outcome).Distinct().ToListAsync(token);
        delivery.Status = outcomes.Contains(EmailAcceptance.Accepted) ? "Sent"
            : outcomes.Contains(EmailAcceptance.Unknown) ? "Uncertain"
            : reason is EmailDeliveryReason.Superseded or EmailDeliveryReason.Ineligible or EmailDeliveryReason.RequestExpired
                ? "Cancelled"
            : "Failed";
        delivery.OutcomeReason = delivery.Status == "Sent" ? null : reason;
        delivery.ProcessedAt = now;
        delivery.AvailableAt = null;
        delivery.LeaseUntil = null;
    }

    // All callers hold the delivery lock. Keep the claim snapshot independent of EF's identity map.
    private async Task SaveAsync(PasswordResetEmailDelivery delivery, CancellationToken token)
    {
        RequireOne(await database.PasswordResetEmailDeliveries.Where(d => d.Id == delivery.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.Status, delivery.Status)
                .SetProperty(d => d.AttemptCount, delivery.AttemptCount)
                .SetProperty(d => d.LeaseUntil, delivery.LeaseUntil)
                .SetProperty(d => d.AvailableAt, delivery.AvailableAt)
                .SetProperty(d => d.ProcessedAt, delivery.ProcessedAt)
                .SetProperty(d => d.OutcomeReason, delivery.OutcomeReason)
                .SetProperty(d => d.SupersededByDeliveryId, delivery.SupersededByDeliveryId), token));
    }

    private static void RequireOne(int rows)
    {
        if (rows != 1)
        {
            throw new DbUpdateConcurrencyException("Expected one password reset delivery or attempt.");
        }
    }
}
