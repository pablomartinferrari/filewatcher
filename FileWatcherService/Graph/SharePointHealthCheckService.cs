using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Periodically verifies Graph app-only credentials and site access.
/// Logs a distinct SharePointAuthFailure event for expired secrets (AADSTS7000222).
/// </summary>
public sealed class SharePointHealthCheckService : BackgroundService
{
    private readonly GraphSharePointClient _graph;
    private readonly TelemetryState _telemetry;
    private readonly FileWatcherOptions _options;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SharePointHealthCheckService> _logger;

    public SharePointHealthCheckService(
        GraphSharePointClient graph,
        TelemetryState telemetry,
        IOptions<FileWatcherOptions> options,
        IConfiguration configuration,
        ILogger<SharePointHealthCheckService> logger)
    {
        _graph = graph;
        _telemetry = telemetry;
        _options = options.Value;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.HealthCheckIntervalMinutes));

        // Short delay so the Windows service reports Running even if Graph is slow.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken);
            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        WarnIfSecretExpiring();

        try
        {
            await _graph.CheckCredentialAndSiteAccessAsync(cancellationToken);
            _telemetry.LastHealthCheckUtc = DateTimeOffset.UtcNow;
            _telemetry.LastHealthCheckSucceeded = true;
            _logger.LogInformation(
                TelemetryEvents.HealthCheckOkId,
                "{EventName} instance={Instance} Graph credential and site access succeeded for {SiteUrl}",
                TelemetryEvents.HealthCheckOk,
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                _configuration["SharePoint:SiteUrl"]);
        }
        catch (SharePointAuthException ex)
        {
            _telemetry.LastHealthCheckUtc = DateTimeOffset.UtcNow;
            _telemetry.LastHealthCheckSucceeded = false;
            _telemetry.RecordError(ex.Message, ex.ErrorCode);
            _logger.LogError(
                TelemetryEvents.AuthFailureId,
                ex,
                "{EventName} instance={Instance} Graph credential or site access failed. ErrorCode={ErrorCode} ExpiredSecret={ExpiredSecret} AADSTS={Aadsts}",
                TelemetryEvents.SharePointAuthFailure,
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                ex.ErrorCode,
                ex.IsExpiredSecret,
                ex.IsExpiredSecret ? SharePointAuthError.ExpiredSecretCode : ex.ErrorCode);
        }
        catch (Exception ex) when (SharePointAuthError.IsAuthFailure(ex, out var code, out var expired))
        {
            _telemetry.LastHealthCheckUtc = DateTimeOffset.UtcNow;
            _telemetry.LastHealthCheckSucceeded = false;
            _telemetry.RecordError(ex.Message, code);
            _logger.LogError(
                TelemetryEvents.AuthFailureId,
                ex,
                "{EventName} instance={Instance} Graph credential or site access failed. ErrorCode={ErrorCode} ExpiredSecret={ExpiredSecret} AADSTS={Aadsts}",
                TelemetryEvents.SharePointAuthFailure,
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                code,
                expired,
                expired ? SharePointAuthError.ExpiredSecretCode : code);
        }
        catch (Exception ex)
        {
            _telemetry.LastHealthCheckUtc = DateTimeOffset.UtcNow;
            _telemetry.LastHealthCheckSucceeded = false;
            _telemetry.RecordError(ex.Message);
            _logger.LogError(
                ex,
                "SharePoint health check failed. instance={Instance}",
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName);
        }
    }

    private void WarnIfSecretExpiring()
    {
        var expiryRaw = _configuration["SharePoint:ClientSecretExpiryUtc"];
        if (string.IsNullOrWhiteSpace(expiryRaw))
            return;

        if (!DateTimeOffset.TryParse(expiryRaw, out var expiry))
        {
            _logger.LogWarning("SharePoint:ClientSecretExpiryUtc is not a valid date: {Value}", expiryRaw);
            return;
        }

        var remaining = expiry - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.FromDays(30))
        {
            _logger.LogWarning(
                TelemetryEvents.SecretExpiringId,
                "{EventName} instance={Instance} the Graph client secret expires on {ExpiryUtc} ({Days} day(s) remaining). Rotate it before it expires to avoid silent upload failures.",
                TelemetryEvents.SharePointSecretExpiring,
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                expiry,
                Math.Max(0, (int)Math.Ceiling(remaining.TotalDays)));
        }
    }
}
