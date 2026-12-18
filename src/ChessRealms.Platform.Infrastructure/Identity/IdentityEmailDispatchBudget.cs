namespace ChessRealms.Platform.Infrastructure.Identity;

internal sealed class IdentityEmailDispatchBudget(
    CancellationToken attemptToken, IdentityEmailDispatchOptions options, TimeProvider clock) : IDisposable
{
    private CancellationTokenSource? _finalization;

    public CancellationToken AttemptToken { get; } = attemptToken;
    public TimeSpan LeaseDuration => options.LeaseDuration;
    public TimeSpan FinalizeTimeout => options.FinalizeTimeout;
    public int MaxRecoveries => options.MaxRecoveries;

    // Use the original claim's deadline. The dispatcher must still check ownership under the row lock.
    public CancellationToken GetFinalizationToken(DateTimeOffset leaseUntil)
    {
        if (_finalization is null)
        {
            TimeSpan remaining = leaseUntil - clock.GetUtcNow();
            TimeSpan timeout = remaining < options.FinalizeTimeout ? remaining : options.FinalizeTimeout;
            _finalization = new CancellationTokenSource(timeout > TimeSpan.Zero ? timeout : TimeSpan.Zero, clock);
        }
        return _finalization.Token;
    }

    public void Dispose() => _finalization?.Dispose();
}
