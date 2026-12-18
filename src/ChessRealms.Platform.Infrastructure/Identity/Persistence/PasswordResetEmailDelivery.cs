namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

public sealed class PasswordResetEmailDelivery : EmailDelivery
{
    public required string SecurityStamp { get; init; }
}
