namespace ChessRealms.Platform.Infrastructure.Identity;

internal interface IIdentityEmailDispatcher
{
    Task<bool> DispatchNextAsync(CancellationToken cancellationToken);
}
