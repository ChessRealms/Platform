namespace ChessRealms.Platform.Application.Games;

public static class QuickPlayRetention
{
    private static readonly TimeSpan RecoveryWindow = TimeSpan.FromMinutes(10);

    public static DateTimeOffset Cutoff(DateTimeOffset now) => now - RecoveryWindow;
}
