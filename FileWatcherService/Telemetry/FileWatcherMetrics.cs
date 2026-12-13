using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FileWatcherService;

public sealed class FileWatcherMetrics : IDisposable
{
    public const string MeterName = "FileWatcherService";
    public const string ActivitySourceName = "FileWatcherService";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    private readonly Meter _meter;
    private readonly Counter<long> _uploaded;
    private readonly Counter<long> _failures;

    public FileWatcherMetrics(TelemetryState state)
    {
        _meter = new Meter(MeterName, "1.0.0");
        _uploaded = _meter.CreateCounter<long>(
            "filewatcher.files.uploaded",
            unit: "{file}",
            description: "Files successfully uploaded to SharePoint");
        _failures = _meter.CreateCounter<long>(
            "filewatcher.files.upload_failures",
            unit: "{file}",
            description: "File upload failures");
        _meter.CreateObservableGauge(
            "filewatcher.backlog.count",
            () => state.BacklogCount,
            unit: "{file}",
            description: "Pending backlog count (files not yet successfully uploaded)");
        _meter.CreateObservableGauge(
            "filewatcher.upload.seconds_since_last_success",
            () => state.SecondsSinceLastSuccess,
            unit: "s",
            description: "Seconds since the last successful upload");
    }

    public void RecordUploaded() => _uploaded.Add(1);

    public void RecordFailure() => _failures.Add(1);

    public void Dispose()
    {
        _meter.Dispose();
    }
}
