namespace ChessRealms.Platform.Infrastructure.Identity;

public sealed class IdentityEmailDispatchOptions
{
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan FinalizeTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);
    public int MaxRecoveries { get; set; } = 1;
    public TimeSpan PollDelay { get; set; } = TimeSpan.FromSeconds(2);
}
