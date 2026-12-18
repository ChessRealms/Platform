namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

// Only the concrete queues are mapped. No shared table or cross-queue identity.
public abstract class EmailDelivery : ILeasedDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "Queued";
    public int AttemptCount { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset? AvailableAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public EmailDeliveryReason? OutcomeReason { get; set; }

    // Historical marker. The replacement can be deleted before this delivery.
    public Guid? SupersededByDeliveryId { get; set; }
}
