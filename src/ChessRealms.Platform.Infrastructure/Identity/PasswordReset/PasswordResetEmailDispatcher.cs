using System.Text;

using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity.PasswordReset;

internal sealed class PasswordResetEmailDispatcher(IdentityDbContext database, UserManager<PlatformUser> users,
    IPasswordResetEmailSender sender, IOptions<PasswordResetOptions> options,
    ILogger<PasswordResetEmailDispatcher> logger) : IIdentityEmailDispatcher
{
    public async Task<bool> DispatchNextAsync(IdentityEmailDispatchBudget budget)
    {
        var queue = new PasswordResetEmailQueue(database, options.Value);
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
            string link = await CreateLinkAsync(user);
            if (await queue.CanSendAsync(claim, user, budget.FinalizeTimeout, token))
            {
                token.ThrowIfCancellationRequested();
                submitting = true;
                result = await SendAsync(user.Email!, link, token);
            }
        }
        catch (EmailSendCanceledException cancellation) when (token.IsCancellationRequested)
        {
            result = cancellation.Result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancellation during submission alone cannot rule out acceptance.
            result = submitting ? EmailSendResult.Unknown : null;
        }
        await queue.FinishAsync(claim, result, budget);
        return true;
    }

    private async Task<string> CreateLinkAsync(PlatformUser user)
    {
        string token = await users.GeneratePasswordResetTokenAsync(user);
        string encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        // The fragment stays in the browser. The API receives the token only in the POST body.
        return $"{options.Value.ResetUrl}#userId={user.Id:D}&token={encodedToken}";
    }

    private async Task<EmailSendResult> SendAsync(string recipient, string link, CancellationToken cancellationToken)
    {
        try
        {
            var result = await sender.SendPasswordResetAsync(recipient, link, cancellationToken);
            if (result.Acceptance != EmailAcceptance.Accepted)
            {
                logger.LogWarning("Password reset email acceptance was not confirmed ({Failure}).", result.Failure);
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Password reset email provider failed ({ExceptionType}).", exception.GetType().Name);
            return EmailSendResult.NotAccepted(EmailSendFailure.ProviderFailure);
        }
    }
}
