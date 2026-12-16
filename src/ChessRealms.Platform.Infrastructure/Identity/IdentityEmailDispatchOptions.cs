namespace ChessRealms.Platform.Infrastructure.Identity;

public sealed class IdentityEmailDispatchOptions
{
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan PollDelay { get; set; } = TimeSpan.FromSeconds(2);
}
