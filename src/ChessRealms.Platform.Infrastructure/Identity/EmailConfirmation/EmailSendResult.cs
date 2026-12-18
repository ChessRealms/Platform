namespace ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

public enum EmailAcceptance
{
    Accepted,
    NotAccepted,
    Unknown
}

// Legacy dispatch propagates cancellation. A leased owner can still persist the evidence.
internal sealed class EmailSendCanceledException(EmailSendResult result, CancellationToken token)
    : OperationCanceledException(token)
{
    public EmailSendResult Result { get; } = result;
}

public sealed record EmailSendResult
{
    private EmailSendResult(EmailAcceptance acceptance, EmailSendFailure? failure)
    {
        Acceptance = acceptance;
        Failure = failure;
    }

    public EmailAcceptance Acceptance { get; }
    public EmailSendFailure? Failure { get; }

    // The dispatcher still owns eligibility and the per-delivery recovery limit.
    public bool CanRecover => Failure == EmailSendFailure.TransportInterrupted;

    public static EmailSendResult Accepted { get; } = new(EmailAcceptance.Accepted, null);
    public static EmailSendResult Unknown { get; } = new(EmailAcceptance.Unknown, EmailSendFailure.TransportInterrupted);
    public static EmailSendResult NotAccepted(EmailSendFailure failure) => new(EmailAcceptance.NotAccepted, failure);
}
