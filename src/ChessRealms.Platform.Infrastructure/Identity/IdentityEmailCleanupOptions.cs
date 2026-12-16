namespace ChessRealms.Platform.Infrastructure.Identity;

public sealed class IdentityEmailCleanupOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);
    public int BatchSize { get; set; } = 250;
    public TimeSpan BatchTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
