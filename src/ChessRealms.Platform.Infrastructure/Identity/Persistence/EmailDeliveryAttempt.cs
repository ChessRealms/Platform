using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

public abstract class EmailDeliveryAttempt
{
    public Guid DeliveryId { get; init; }
    public int AttemptNumber { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; set; }
    public EmailAcceptance? Outcome { get; set; }
    public EmailDeliveryReason? Reason { get; set; }
}

public sealed class ConfirmationEmailDeliveryAttempt : EmailDeliveryAttempt;

public sealed class PasswordResetEmailDeliveryAttempt : EmailDeliveryAttempt;
