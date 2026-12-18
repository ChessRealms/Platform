namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

public sealed class ConfirmationEmailDelivery : EmailDelivery
{
    public string? FailureCode { get; set; }
}
