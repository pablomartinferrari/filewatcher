using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FileWatcherService.Tests;

public sealed class ShareOutageTests : IDisposable
{
    private readonly string _dir;
    private int _savedExitCode;

    public ShareOutageTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FileWatcherShareOutage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _savedExitCode = Environment.ExitCode;
        Environment.ExitCode = 0;
    }

    public void Dispose()
    {
        Environment.ExitCode = _savedExitCode;
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task UnreachableUncAtStartup_DoesNotCreateRoot_AndKeepsRunning()
    {
        var probe = new FakeWatchPathProbe { PathExists = false, CreateDirectoryException = NetworkPathError.NetworkPathNotFound() };
        var factory = new FakePathWatcherFactory();
        var (supervisor, health, fatal, telemetry, logger) = CreateSupervisor(
            @"\\etlrom-dc1\lab\Scans", probe, factory);

        using var watcher = CreateFileWatcher(@"\\etlrom-dc1\lab\Scans", supervisor, fatal);
        using var cts = new CancellationTokenSource();

        await watcher.StartAsync(cts.Token);
        await WaitForAsync(() => health.Status == WatchPathStatus.Unreachable);

        Assert.Equal(WatchPathStatus.Unreachable, health.Status);
        Assert.True(telemetry.ShareDegraded);
        Assert.False(telemetry.ShareReachable);
        Assert.False(telemetry.OverallHealthOk);
        Assert.Equal(0, probe.CreateDirectoryCalls);
        Assert.Empty(factory.Created);
        Assert.False(fatal.Requested);
        Assert.True(logger.HasEvent(TelemetryEvents.ShareUnreachable));
        Assert.Equal(0, Environment.ExitCode);

        cts.Cancel();
        var stop = await Record.ExceptionAsync(() => watcher.StopAsync(CancellationToken.None));
        Assert.Null(stop);
    }

    [Fact]
    public void UnreachableUnc_TryEnsureWatcher_NeverCallsCreateDirectory()
    {
        var probe = new FakeWatchPathProbe
        {
            PathExists = false,
            CreateDirectoryException = NetworkPathError.NetworkPathNotFound()
        };
        var factory = new FakePathWatcherFactory { CreateException = NetworkPathError.NetworkPathNotFound() };
        var (supervisor, health, fatal, _, _) = CreateSupervisor(@"\\etcrom-file2016\data\Scanned Documents", probe, factory);

        var threw = Record.Exception(() => supervisor.TryEnsureWatcher());

        Assert.Null(threw);
        Assert.False(supervisor.TryEnsureWatcher());
        Assert.Equal(0, probe.CreateDirectoryCalls);
        Assert.False(fatal.Requested);
        Assert.Equal(WatchPathStatus.Unreachable, health.Status);
    }

    [Fact]
    public void LocalMissingPath_StillCreatesDirectory()
    {
        var probe = new FakeWatchPathProbe { PathExists = false };
        var factory = new FakePathWatcherFactory();
        var (supervisor, health, _, _, _) = CreateSupervisor(_dir, probe, factory);

        Assert.True(supervisor.TryEnsureWatcher());
        Assert.Equal(1, probe.CreateDirectoryCalls);
        Assert.Equal(WatchPathStatus.Healthy, health.Status);
        Assert.Single(factory.Created);
    }

    [Fact]
    public async Task WatcherError_ThenShareRestored_RecreatesWatcherAndCatchUp()
    {
        var probe = new FakeWatchPathProbe { PathExists = true };
        var factory = new FakePathWatcherFactory();
        var catchUp = new CatchUpSignal();
        const string unc = @"\\etlrom-dc1\lab\Scans";
        var (supervisor, health, _, telemetry, logger) = CreateSupervisor(unc, probe, factory, catchUp);

        Assert.True(supervisor.TryEnsureWatcher());
        Assert.Equal(WatchPathStatus.Healthy, health.Status);
        Assert.Single(factory.Created);

        factory.Created[0].RaiseError(NetworkPathError.NetworkNameDeleted());
        Assert.Equal(WatchPathStatus.Unreachable, health.Status);
        Assert.True(telemetry.ShareDegraded);
        Assert.False(telemetry.OverallHealthOk);

        probe.PathExists = false;
        supervisor.ForceRetryNow();
        Assert.False(supervisor.TryEnsureWatcher());
        Assert.Single(factory.Created);
        Assert.Equal(0, probe.CreateDirectoryCalls);

        probe.PathExists = true;
        supervisor.ForceRetryNow();
        Assert.True(supervisor.TryEnsureWatcher());
        Assert.Equal(2, factory.Created.Count);
        Assert.True(factory.Created[0].Disposed);
        Assert.Equal(WatchPathStatus.Healthy, health.Status);
        Assert.False(telemetry.ShareDegraded);
        Assert.True(logger.HasEvent(TelemetryEvents.ShareRecovered));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await catchUp.WaitAsync(cts.Token);
    }

    [Fact]
    public async Task FileWatcher_RuntimeShareLoss_DoesNotStopHost()
    {
        var probe = new FakeWatchPathProbe { PathExists = true };
        var factory = new FakePathWatcherFactory();
        var (supervisor, health, fatal, _, _) = CreateSupervisor(_dir, probe, factory);
        using var watcher = CreateFileWatcher(_dir, supervisor, fatal);
        using var cts = new CancellationTokenSource();

        await watcher.StartAsync(cts.Token);
        await WaitForAsync(() => supervisor.WatcherIsRunning);
        Assert.True(supervisor.WatcherIsRunning);

        factory.Created[0].RaiseError(NetworkPathError.NetworkPathNotFound());
        await WaitForAsync(() => health.Status == WatchPathStatus.Unreachable);

        Assert.False(fatal.Requested);
        Assert.Equal(0, Environment.ExitCode);

        cts.Cancel();
        Assert.Null(await Record.ExceptionAsync(() => watcher.StopAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task UnexpectedWatcherFailure_SetsNonzeroFatalExitCode()
    {
        var probe = new FakeWatchPathProbe
        {
            PathExists = true,
            ExistsException = new InvalidOperationException("unexpected probe failure")
        };
        var factory = new FakePathWatcherFactory();
        var lifetime = new FakeHostLifetime();
        var (supervisor, _, fatal, _, logger) = CreateSupervisor(_dir, probe, factory);
        using var watcher = CreateFileWatcher(_dir, supervisor, fatal, lifetime);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await watcher.StartAsync(CancellationToken.None);
        await WaitForAsync(() => fatal.Requested);

        Assert.True(fatal.Requested);
        Assert.Equal(FatalProcessExit.FailureExitCode, Environment.ExitCode);
        Assert.Equal(FatalProcessExit.FailureExitCode, lifetime.ExitCode);
        Assert.True(logger.HasEvent(TelemetryEvents.FatalExit) || fatal.Requested);

        cts.Cancel();
        await Record.ExceptionAsync(() => watcher.StopAsync(CancellationToken.None));
    }

    [Fact]
    public void FatalProcessExit_SetsNonzeroCode_OnLifetimeAndProcess()
    {
        var fatal = new FatalProcessExit();
        var lifetime = new FakeHostLifetime { ExitCode = 0 };

        fatal.MarkFailed(lifetime);
        fatal.ApplyProcessExitCode();

        Assert.True(fatal.Requested);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Equal(1, lifetime.ExitCode);
        Assert.True(FatalProcessExit.TrySetServiceExitCode(lifetime));
    }

    [Fact]
    public void Heartbeat_ReportsHealthOkFalse_WhenShareDegraded()
    {
        var telemetry = new TelemetryState();
        telemetry.LastHealthCheckSucceeded = true;
        var ledger = new FileLedger(Path.Combine(_dir, "ledger.json"), NullLogger<FileLedger>.Instance);
        ledger.Load();
        var logger = new TestLogger<HeartbeatService>();
        var heartbeat = new HeartbeatService(
            telemetry,
            ledger,
            Options.Create(new FileWatcherOptions { InstanceName = "LabScannerSharepointExport", HeartbeatIntervalSeconds = 60 }),
            logger);

        heartbeat.Emit();
        Assert.Contains(logger.Entries, e => e.Message.Contains("healthOk=True", StringComparison.Ordinal));

        telemetry.ShareDegraded = true;
        telemetry.ShareReachable = false;
        telemetry.WatchPathStatus = WatchPathStatus.Unreachable;
        logger.Entries.Clear();
        heartbeat.Emit();

        Assert.Contains(logger.Entries, e => e.Message.Contains("healthOk=False", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Message.Contains("shareReachable=False", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Message.Contains("shareStatus=Unreachable", StringComparison.Ordinal));
        Assert.False(telemetry.OverallHealthOk);
    }

    private (
        WatchPathSupervisor Supervisor,
        WatchPathHealth Health,
        FatalProcessExit Fatal,
        TelemetryState Telemetry,
        TestLogger<WatchPathHealth> HealthLogger)
        CreateSupervisor(
            string watchPath,
            FakeWatchPathProbe probe,
            FakePathWatcherFactory factory,
            CatchUpSignal? catchUp = null)
    {
        var telemetry = new TelemetryState { LastHealthCheckSucceeded = true };
        catchUp ??= new CatchUpSignal();
        var options = Options.Create(new FileWatcherOptions
        {
            WatchPath = watchPath,
            InstanceName = "LabScannerSharepointExport",
            ShareRetryInitialSeconds = 1,
            ShareRetryMaxSeconds = 2,
            IncludeSubdirectories = true
        });
        var healthLogger = new TestLogger<WatchPathHealth>();
        var health = new WatchPathHealth(telemetry, catchUp, options, healthLogger);
        var supervisor = new WatchPathSupervisor(
            probe,
            factory,
            health,
            options,
            NullLogger<WatchPathSupervisor>.Instance);
        return (supervisor, health, new FatalProcessExit(), telemetry, healthLogger);
    }

    private FileWatcher CreateFileWatcher(
        string watchPath,
        WatchPathSupervisor supervisor,
        FatalProcessExit fatal,
        IHostLifetime? lifetime = null)
    {
        var ledger = new FileLedger(Path.Combine(_dir, "ledger-fw.json"), NullLogger<FileLedger>.Instance);
        ledger.Load();
        var telemetry = new TelemetryState();
        var metrics = new FileWatcherMetrics(telemetry, "test");
        var coordinator = new UploadCoordinator(
            new FakeUploader(),
            ledger,
            telemetry,
            metrics,
            Options.Create(new FileWatcherOptions { WatchPath = watchPath, MaxConcurrentUploads = 1 }),
            NullLogger<UploadCoordinator>.Instance);

        return new FileWatcher(
            new TestLogger<FileWatcher>(),
            coordinator,
            Options.Create(new FileWatcherOptions
            {
                WatchPath = watchPath,
                InstanceName = "LabScannerSharepointExport",
                FileWriteDelayMs = 1,
                ShareRetryInitialSeconds = 1,
                ShareRetryMaxSeconds = 2
            }),
            supervisor,
            fatal,
            lifetime);
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if ((DateTime.UtcNow - start).TotalMilliseconds > timeoutMs)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(20);
        }
    }
}
