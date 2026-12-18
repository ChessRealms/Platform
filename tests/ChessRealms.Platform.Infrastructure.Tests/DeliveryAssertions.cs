using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

internal static class DeliveryAssertions
{
    public static void Owns(ILeasedDelivery delivery, EmailDeliveryAttempt open, Guid id, int number)
    {
        Assert.Equal(id, delivery.Id);
        Assert.Equal(number, delivery.AttemptCount);
        Assert.Equal(id, open.DeliveryId);
        Assert.Equal(number, open.AttemptNumber);
        Assert.True(delivery.LeaseUntil > open.StartedAt);
        Assert.Null(open.FinishedAt);
        Assert.Null(open.Outcome);
        Assert.Null(open.Reason);
    }

    public static void Closed(ILeasedDelivery delivery, IReadOnlyList<EmailDeliveryAttempt> attempts, int count)
    {
        Assert.Null(delivery.LeaseUntil);
        Assert.Equal(count, delivery.AttemptCount);
        Assert.Equal(count, attempts.Count);
        Assert.All(attempts, (attempt, index) =>
        {
            Assert.Equal(delivery.Id, attempt.DeliveryId);
            Assert.Equal(index + 1, attempt.AttemptNumber);
            Assert.NotNull(attempt.Outcome);
            Assert.NotNull(attempt.FinishedAt);
        });
    }
}
