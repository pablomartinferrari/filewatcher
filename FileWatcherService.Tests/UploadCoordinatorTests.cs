using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FileWatcherService.Tests;

public sealed class UploadCoordinatorTests : IDisposable
{
    private readonly string _dir;

    public UploadCoordinatorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FileWatcherUploadTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task DoesNotReupload_AlreadyUploadedFile()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        await File.WriteAllTextAsync(file, "hello");
        var info = new FileInfo(file);

        var (coordinator, ledger, uploader, _) = Create(skipIfExists: false);
        ledger.MarkUploaded(file, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));

        await coordinator.ProcessFileAsync(file, CancellationToken.None);

        Assert.Empty(uploader.Uploaded);
        Assert.Equal(FileLedgerStatus.Uploaded, ledger.Get(file)!.Status);
    }

    [Fact]
    public async Task UploadsMissingFile_AndRecordsSuccess()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        await File.WriteAllTextAsync(file, "hello");

        var (coordinator, ledger, uploader, telemetry) = Create(skipIfExists: false);
        await coordinator.ProcessFileAsync(file, CancellationToken.None);

        Assert.Equal(new[] { file }, uploader.Uploaded);
        Assert.Equal(FileLedgerStatus.Uploaded, ledger.Get(file)!.Status);
        Assert.Equal(file, telemetry.LastSuccessFile);
        Assert.Equal(0, ledger.CountBacklog());
    }

    [Fact]
    public async Task RecordsFailure_WithoutMarkingUploaded()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        await File.WriteAllTextAsync(file, "hello");

        var (coordinator, ledger, uploader, telemetry) = Create(skipIfExists: false);
        uploader.Exception = new InvalidOperationException("graph 500");

        await coordinator.ProcessFileAsync(file, CancellationToken.None);

        Assert.Equal(FileLedgerStatus.Failed, ledger.Get(file)!.Status);
        Assert.Contains("graph 500", ledger.Get(file)!.LastError);
        Assert.Equal("graph 500", telemetry.LastError);
        Assert.Equal(1, ledger.CountBacklog());
    }

    [Fact]
    public async Task SkipIfExists_MarksSkipped_AndDoesNotUpload()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        await File.WriteAllTextAsync(file, "hello");

        var (coordinator, ledger, uploader, _) = Create(skipIfExists: true);
        uploader.RemoteExists = true;

        await coordinator.ProcessFileAsync(file, CancellationToken.None);

        Assert.Empty(uploader.Uploaded);
        Assert.Equal(FileLedgerStatus.SkippedRemoteExists, ledger.Get(file)!.Status);
    }

    [Fact]
    public async Task AuthFailure_IsRecordedOnLedger()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        await File.WriteAllTextAsync(file, "hello");

        var (coordinator, ledger, uploader, telemetry) = Create(skipIfExists: false);
        uploader.Exception = new SharePointAuthException(
            "SharePointAuthFailure: expired client secret (AADSTS7000222).",
            "AADSTS7000222",
            isExpiredSecret: true);

        await coordinator.ProcessFileAsync(file, CancellationToken.None);

        Assert.Equal(FileLedgerStatus.Failed, ledger.Get(file)!.Status);
        Assert.Equal("AADSTS7000222", ledger.Get(file)!.LastErrorCode);
        Assert.Equal("AADSTS7000222", telemetry.LastErrorCode);
    }

    private (UploadCoordinator Coordinator, FileLedger Ledger, FakeUploader Uploader, TelemetryState Telemetry) Create(bool skipIfExists)
    {
        var ledger = new FileLedger(Path.Combine(_dir, "ledger.json"), NullLogger<FileLedger>.Instance);
        ledger.Load();
        var telemetry = new TelemetryState();
        var metrics = new FileWatcherMetrics(telemetry, "test");
        var uploader = new FakeUploader();
        var options = Options.Create(new FileWatcherOptions
        {
            WatchPath = _dir,
            SkipIfExistsInSharePoint = skipIfExists,
            MaxConcurrentUploads = 2
        });
        var coordinator = new UploadCoordinator(
            uploader,
            ledger,
            telemetry,
            metrics,
            options,
            NullLogger<UploadCoordinator>.Instance);
        return (coordinator, ledger, uploader, telemetry);
    }

    private sealed class FakeUploader : ISharePointUploader
    {
        public List<string> Uploaded { get; } = new();
        public Exception? Exception { get; set; }
        public bool RemoteExists { get; set; }

        public Task UploadAsync(string localFilePath) => UploadAsync(localFilePath, CancellationToken.None);

        public Task UploadAsync(string localFilePath, CancellationToken cancellationToken)
        {
            if (Exception is not null)
                return Task.FromException(Exception);
            Uploaded.Add(localFilePath);
            return Task.CompletedTask;
        }

        public Task<bool> RemoteFileExistsAsync(string localFilePath, CancellationToken cancellationToken = default)
            => Task.FromResult(RemoteExists);
    }
}
