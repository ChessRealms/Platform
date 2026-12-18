namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

internal interface ILeasedDelivery
{
    Guid Id { get; }
    int AttemptCount { get; }
    DateTimeOffset? LeaseUntil { get; }
}
