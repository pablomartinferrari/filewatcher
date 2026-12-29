using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FileWatcherService.Tests;

public sealed class ReconciliationShareTests : IDisposable
{
    private readonly string _dir;

    public ReconciliationShareTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FileWatcherReconcileShare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void Discover_RootNetworkError_IsUnreachable_NotSkippedFolder()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        var listing = new ThrowOnRootListing(_dir, NetworkPathError.NetworkNameDeleted());

        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);

        Assert.True(result.RootUnreachable);
        Assert.Empty(result.Files);
        Assert.Empty(result.SkippedFolders);
        Assert.Contains(result.UnreachableFolders, p => PathsEqual(p, _dir));
        Assert.False(result.IsPartial);
    }

    [Fact]
    public void Discover_SubfolderNetworkError_IsPartial_NotAccessDenied()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        var open = Path.Combine(_dir, "open");
        Directory.CreateDirectory(open);
        File.WriteAllText(Path.Combine(open, "nested.tif"), "b");
        var dropped = Path.Combine(_dir, "dfs-link");
        Directory.CreateDirectory(dropped);
        File.WriteAllText(Path.Combine(dropped, "gone.pdf"), "x");

        var listing = new ThrowOnFolderListing(dropped, NetworkPathError.NetworkPathNotFound());
        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);

        Assert.False(result.RootUnreachable);
        Assert.True(result.IsPartial);
        Assert.Contains(result.Files, f => Path.GetFileName(f.FullPath) == "keep.pdf");
        Assert.Contains(result.Files, f => Path.GetFileName(f.FullPath) == "nested.tif");
        Assert.DoesNotContain(result.Files, f => Path.GetFileName(f.FullPath) == "gone.pdf");
        Assert.Contains(result.UnreachableFolders, p => PathsEqual(p, dropped));
        Assert.DoesNotContain(result.SkippedFolders, p => PathsEqual(p, dropped));
    }

    [Fact]
    public void Discover_AccessDenied_StillSkipped_NotUnreachable()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.pdf"), "x");

        var listing = new DenyFolderListing(locked);
        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);

        Assert.False(result.RootUnreachable);
        Assert.False(result.IsPartial);
        Assert.Contains(result.SkippedFolders, p => PathsEqual(p, locked));
        Assert.Empty(result.UnreachableFolders);
        Assert.DoesNotContain(result.Files, f => Path.GetFileName(f.FullPath) == "secret.pdf");
    }

    [Fact]
    public async Task Reconcile_RootUnreachable_EmitsShareUnreachable_NotNormalOk()
    {
        var listing = new ThrowOnRootListing(_dir, NetworkPathError.NetworkPathNotFound());
        var created = CreateService(listing);

        await created.Service.ReconcileAsync(CancellationToken.None);

        Assert.Equal("Unreachable", created.Telemetry.LastReconcileOutcome);
        Assert.Equal(WatchPathStatus.Unreachable, created.Health.Status);
        Assert.True(created.Telemetry.ShareDegraded);
        Assert.False(created.Telemetry.OverallHealthOk);
        Assert.True(created.HealthLogger.HasEvent(TelemetryEvents.ShareUnreachable));
        Assert.Contains(created.Logger.Entries, e =>
            e.Id.Name == TelemetryEvents.ReconcileSummary && e.Message.Contains("outcome=Unreachable"));
        Assert.DoesNotContain(created.Logger.Entries, e => e.Id.Name == TelemetryEvents.SkippedFolder);
        Assert.DoesNotContain(created.Logger.Entries, e => e.Id.Name == TelemetryEvents.UploadFailure);
    }

    [Fact]
    public async Task Reconcile_PartialScan_EmitsPartial_AndStillUploadsReachableFiles()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "hello");
        var dropped = Path.Combine(_dir, "offline");
        Directory.CreateDirectory(dropped);
        File.WriteAllText(Path.Combine(dropped, "miss.pdf"), "x");

        var listing = new ThrowOnFolderListing(dropped, NetworkPathError.NetworkNameDeleted());
        var created = CreateService(listing);

        await created.Service.ReconcileAsync(CancellationToken.None);

        Assert.Equal("Partial", created.Telemetry.LastReconcileOutcome);
        Assert.Equal(WatchPathStatus.Partial, created.Health.Status);
        Assert.True(created.Telemetry.ShareDegraded);
        Assert.True(created.Telemetry.ShareReachable);
        Assert.False(created.Telemetry.OverallHealthOk);
        Assert.True(created.HealthLogger.HasEvent(TelemetryEvents.PartialScan));
        Assert.Contains(created.Logger.Entries, e =>
            e.Id.Name == TelemetryEvents.ReconcileSummary && e.Message.Contains("outcome=Partial"));
        Assert.Contains(created.Uploader.Uploaded, p => Path.GetFileName(p) == "keep.pdf");
        Assert.DoesNotContain(created.Logger.Entries, e => e.Id.Name == TelemetryEvents.SkippedFolder);
        Assert.DoesNotContain(created.Logger.Entries, e => e.Id.Name == TelemetryEvents.UploadFailure);
    }

    [Fact]
    public async Task Reconcile_AccessDeniedFolder_LogsSkipped_NotPartialOrUploadFailure()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "hello");
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.pdf"), "x");

        var listing = new DenyFolderListing(locked);
        var created = CreateService(listing);

        await created.Service.ReconcileAsync(CancellationToken.None);

        Assert.Equal("Ok", created.Telemetry.LastReconcileOutcome);
        Assert.Equal(WatchPathStatus.Healthy, created.Health.Status);
        Assert.False(created.Telemetry.ShareDegraded);
        Assert.True(created.Logger.HasEvent(TelemetryEvents.SkippedFolder));
        Assert.False(created.HealthLogger.HasEvent(TelemetryEvents.PartialScan));
        Assert.False(created.HealthLogger.HasEvent(TelemetryEvents.ShareUnreachable));
        Assert.DoesNotContain(created.Logger.Entries, e => e.Id.Name == TelemetryEvents.UploadFailure);
    }

    private CreatedService CreateService(IDirectoryListing listing)
    {
        var ledger = new FileLedger(Path.Combine(_dir, "ledger.json"), NullLogger<FileLedger>.Instance);
        ledger.Load();
        var telemetry = new TelemetryState { LastHealthCheckSucceeded = true };
        var options = Options.Create(new FileWatcherOptions
        {
            WatchPath = _dir,
            InstanceName = "FileWatcherService",
            IncludeSubdirectories = true,
            MaxConcurrentUploads = 1
        });
        var catchUp = new CatchUpSignal();
        var healthLogger = new TestLogger<WatchPathHealth>();
        var health = new WatchPathHealth(telemetry, catchUp, options, healthLogger);
        var uploader = new FakeUploader();
        var metrics = new FileWatcherMetrics(telemetry, "FileWatcherService");
        var coordinator = new UploadCoordinator(
            uploader,
            ledger,
            telemetry,
            metrics,
            options,
            NullLogger<UploadCoordinator>.Instance);
        var logger = new TestLogger<ReconciliationService>();
        var service = new ReconciliationService(
            coordinator,
            ledger,
            telemetry,
            health,
            catchUp,
            listing,
            options,
            logger);
        return new CreatedService(service, telemetry, logger, health, healthLogger, uploader);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private sealed record CreatedService(
        ReconciliationService Service,
        TelemetryState Telemetry,
        TestLogger<ReconciliationService> Logger,
        WatchPathHealth Health,
        TestLogger<WatchPathHealth> HealthLogger,
        FakeUploader Uploader);

    private sealed class DenyFolderListing : IDirectoryListing
    {
        private readonly string _deny;
        private readonly IDirectoryListing _inner = FileSystemDirectoryListing.Instance;

        public DenyFolderListing(string deny) => _deny = Path.GetFullPath(deny);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public IEnumerable<string> EnumerateFiles(string path)
        {
            if (IsDenied(path))
                throw new UnauthorizedAccessException(path);
            return _inner.EnumerateFiles(path);
        }

        public IEnumerable<string> EnumerateDirectories(string path)
        {
            if (IsDenied(path))
                throw new UnauthorizedAccessException(path);
            return _inner.EnumerateDirectories(path);
        }

        public FileAttributes GetAttributes(string path)
        {
            if (IsDenied(path))
                throw new UnauthorizedAccessException(path);
            return _inner.GetAttributes(path);
        }

        private bool IsDenied(string path) =>
            string.Equals(Path.GetFullPath(path), _deny, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ThrowOnFolderListing : IDirectoryListing
    {
        private readonly string _target;
        private readonly Exception _exception;
        private readonly IDirectoryListing _inner = FileSystemDirectoryListing.Instance;

        public ThrowOnFolderListing(string target, Exception exception)
        {
            _target = Path.GetFullPath(target);
            _exception = exception;
        }

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public IEnumerable<string> EnumerateFiles(string path)
        {
            if (IsTarget(path))
                throw _exception;
            return _inner.EnumerateFiles(path);
        }

        public IEnumerable<string> EnumerateDirectories(string path)
        {
            if (IsTarget(path))
                throw _exception;
            return _inner.EnumerateDirectories(path);
        }

        public FileAttributes GetAttributes(string path) => _inner.GetAttributes(path);

        private bool IsTarget(string path) =>
            string.Equals(Path.GetFullPath(path), _target, StringComparison.OrdinalIgnoreCase);
    }
}
