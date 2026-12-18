using System.Text;

using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

public sealed class ConfirmationEmailDispatcher(IdentityDbContext database, UserManager<PlatformUser> users,
    IConfirmationEmailSender sender, IOptions<EmailConfirmationOptions> options,
    ILogger<ConfirmationEmailDispatcher> logger, IOptions<IdentityEmailDispatchOptions> dispatchOptions,
    TimeProvider clock) : IIdentityEmailDispatcher
{
    public async Task<bool> DispatchNextAsync(CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(dispatchOptions.Value.AttemptTimeout, clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var budget = new IdentityEmailDispatchBudget(attempt.Token, dispatchOptions.Value, clock);
        return await DispatchNextAsync(budget);
    }

    Task<bool> IIdentityEmailDispatcher.DispatchNextAsync(IdentityEmailDispatchBudget budget) => DispatchNextAsync(budget);

    private async Task<bool> DispatchNextAsync(IdentityEmailDispatchBudget budget)
    {
        var queue = new ConfirmationEmailQueue(database);
        var (handled, claim) = await queue.ClaimAsync(budget);
        if (claim is null)
        {
            return handled;
        }

        EmailSendResult? result = null;
        bool submitting = false;
        CancellationToken token = budget.AttemptToken;
        try
        {
            var user = await database.Users.AsNoTracking().SingleAsync(u => u.Id == claim.UserId, token);
            ConfirmationEmail email = await CreateEmailAsync(claim.DeliveryId, user);
            if (await queue.CanSendAsync(claim, budget.FinalizeTimeout, token))
            {
                token.ThrowIfCancellationRequested();
                submitting = true;
                result = await SendAsync(email, token);
            }
        }
        catch (EmailSendCanceledException cancellation) when (token.IsCancellationRequested)
        {
            result = cancellation.Result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Once the sender takes over, cancellation alone cannot rule out acceptance.
            result = submitting ? EmailSendResult.Unknown : null;
        }
        await queue.FinishAsync(claim, result, budget);
        return true;
    }

    private async Task<ConfirmationEmail> CreateEmailAsync(Guid deliveryId, PlatformUser user)
    {
        string token = await users.GenerateEmailConfirmationTokenAsync(user);
        string link = QueryHelpers.AddQueryString(options.Value.ConfirmationUrl, new Dictionary<string, string?>
        {
            ["userId"] = user.Id.ToString(),
            ["token"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))
        });
        return new(deliveryId, user.Email!, link);
    }

    private async Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken)
    {
        try
        {
            return await sender.SendAsync(email, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Provider exception details may contain credentials or recipient data.
            logger.LogWarning("Confirmation email provider failed ({ExceptionType}).", exception.GetType().Name);
            return EmailSendResult.NotAccepted(EmailSendFailure.ProviderFailure);
        }
    }
}
