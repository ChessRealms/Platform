namespace ChessRealms.Platform.Application.Identity;

public sealed record ConfirmationMetadata(string? SessionToken, DateTimeOffset ExpiresAt, DateTimeOffset ServerNow,
    string DeliveryStatus, DateTimeOffset? ResendAvailableAt, string? FailureCode, Guid? UserId = null);
