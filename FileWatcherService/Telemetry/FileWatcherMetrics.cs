using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FileWatcherService;

public sealed class FileWatcherMetrics : IDisposable
{
    public const string MeterName = "FileWatcherService";
    public const string ActivitySourceName = "FileWatcherService";
    public const string InstanceTagName = "instance";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    private readonly Meter _meter;
    private readonly Counter<long> _uploaded;
    private readonly Counter<long> _failures;
    private readonly KeyValuePair<string, object?> _instanceTag;

    public FileWatcherMetrics(TelemetryState state, FileWatcherInstance instance)
        : this(state, instance.Name)
    {
    }

    public FileWatcherMetrics(TelemetryState state, string instanceName)
    {
        var name = string.IsNullOrWhiteSpace(instanceName)
            ? InstanceNameResolver.DefaultInstanceName
            : instanceName;
        _instanceTag = new KeyValuePair<string, object?>(InstanceTagName, name);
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
            () => new Measurement<long>(state.BacklogCount, _instanceTag),
            unit: "{file}",
            description: "Pending backlog count (files not yet successfully uploaded)");
        _meter.CreateObservableGauge(
            "filewatcher.upload.seconds_since_last_success",
            () => new Measurement<long>((long)state.SecondsSinceLastSuccess, _instanceTag),
            unit: "s",
            description: "Seconds since the last successful upload");
        _meter.CreateObservableGauge(
            "filewatcher.reconcile.skipped_folders",
            () => new Measurement<long>(state.SkippedFolderCount, _instanceTag),
            unit: "{folder}",
            description: "Folders skipped during reconcile because they were inaccessible");
    }

    public void RecordUploaded() => _uploaded.Add(1, _instanceTag);

    public void RecordFailure() => _failures.Add(1, _instanceTag);

    public void Dispose()
    {
        _meter.Dispose();
    }
}
