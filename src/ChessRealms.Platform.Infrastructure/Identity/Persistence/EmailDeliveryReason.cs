namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

// Persist application-owned codes only. Never store provider messages or link data.
public enum EmailDeliveryReason
{
    ProviderNotConfigured,
    ProviderFailure,
    InvalidAddress,
    AuthenticationFailed,
    TemporaryRejection,
    PermanentRejection,
    TransportInterrupted,
    LeaseExpired,
    Superseded,
    AlreadyConfirmed,
    Ineligible,
    RequestExpired
}
