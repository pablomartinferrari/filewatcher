using Microsoft.Extensions.Logging;

namespace FileWatcherService;

/// <summary>
/// Well-known log event names. Keep these stable — Azure alert KQL queries match on them.
/// </summary>
public static class TelemetryEvents
{
    public const string Heartbeat = "FileWatcherHeartbeat";
    public const string SharePointAuthFailure = "SharePointAuthFailure";
    public const string SharePointSecretExpiring = "SharePointSecretExpiring";
    public const string UploadFailure = "FileWatcherUploadFailure";
    public const string HealthCheckOk = "SharePointHealthCheckOk";

    public static readonly EventId HeartbeatId = new(1000, Heartbeat);
    public static readonly EventId AuthFailureId = new(2001, SharePointAuthFailure);
    public static readonly EventId SecretExpiringId = new(2002, SharePointSecretExpiring);
    public static readonly EventId UploadFailureId = new(3001, UploadFailure);
    public static readonly EventId HealthCheckOkId = new(2000, HealthCheckOk);
}
