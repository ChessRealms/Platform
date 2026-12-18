namespace ChessRealms.Platform.Infrastructure.Identity.PasswordReset;

public sealed class PasswordResetOptions
{
    internal static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(30);
    public bool UseDeliveryLeases { get; set; }
    public string? ResetUrl { get; set; }
}
