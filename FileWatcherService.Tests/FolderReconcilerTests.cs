using Microsoft.Extensions.Logging.Abstractions;

namespace FileWatcherService.Tests;

public sealed class FolderReconcilerTests : IDisposable
{
    private readonly string _dir;

    public FolderReconcilerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FileWatcherReconcileTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void Discover_ContinuesWhenSubfolderIsInaccessible()
    {
        File.WriteAllText(Path.Combine(_dir, "visible.pdf"), "a");
        var openSub = Path.Combine(_dir, "open");
        Directory.CreateDirectory(openSub);
        File.WriteAllText(Path.Combine(openSub, "also.pdf"), "y");

        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.pdf"), "x");

        if (OperatingSystem.IsWindows())
        {
            // ACL deny is environment-dependent; still confirm a nested temp tree enumerates.
            var files = FolderReconciler.Discover(_dir, includeSubdirectories: true);
            var names = files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "also.pdf", "secret.pdf", "visible.pdf" }, names);
            return;
        }

        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            IReadOnlyList<DiscoveredFile>? files = null;
            var thrown = Record.Exception(() =>
                files = FolderReconciler.Discover(_dir, includeSubdirectories: true));
            Assert.Null(thrown);
            Assert.NotNull(files);

            var names = files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "also.pdf", "visible.pdf" }, names);
            Assert.DoesNotContain("secret.pdf", names);
        }
        finally
        {
            File.SetUnixFileMode(
                locked,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Discover_SkipsTemporaryFiles_AndFindsRealOnes()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        File.WriteAllText(Path.Combine(_dir, "notes.tmp"), "tmp");
        File.WriteAllText(Path.Combine(_dir, "~$draft.docx"), "office");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "nested.tif"), "b");

        var files = FolderReconciler.Discover(_dir, includeSubdirectories: true);
        var names = files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "keep.pdf", "nested.tif" }, names);
    }

    [Fact]
    public void FindFilesNeedingUpload_SkipsAlreadyUploaded_UnchangedFiles()
    {
        var ledgerPath = Path.Combine(_dir, "ledger.json");
        using var ledger = new FileLedger(ledgerPath, NullLogger<FileLedger>.Instance);
        ledger.Load();

        var done = new DiscoveredFile(Path.Combine(_dir, "done.pdf"), 10, DateTime.UtcNow);
        var missing = new DiscoveredFile(Path.Combine(_dir, "missing.pdf"), 11, DateTime.UtcNow);
        var changed = new DiscoveredFile(Path.Combine(_dir, "changed.pdf"), 99, DateTime.UtcNow);

        ledger.MarkUploaded(done.FullPath, done.Size, new DateTimeOffset(done.LastWriteUtc, TimeSpan.Zero));
        ledger.MarkUploaded(changed.FullPath, 12, new DateTimeOffset(changed.LastWriteUtc.AddHours(-1), TimeSpan.Zero));

        var needed = FolderReconciler.FindFilesNeedingUpload(
            new[] { done, missing, changed },
            ledger,
            DateTime.UtcNow);

        Assert.DoesNotContain(done.FullPath, needed);
        Assert.Contains(missing.FullPath, needed);
        Assert.Contains(changed.FullPath, needed);
    }

    [Fact]
    public void FindFilesNeedingUpload_RetriesFailed_AfterBackoff()
    {
        var ledgerPath = Path.Combine(_dir, "ledger.json");
        using var ledger = new FileLedger(ledgerPath, NullLogger<FileLedger>.Instance);
        ledger.Load();

        var file = new DiscoveredFile(Path.Combine(_dir, "fail.pdf"), 5, DateTime.UtcNow);
        ledger.MarkSeen(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero));
        ledger.MarkInProgress(file.FullPath);
        ledger.MarkFailed(file.FullPath, "graph 401");

        var lastAttempt = ledger.Get(file.FullPath)!.LastAttemptUtc.UtcDateTime;
        var immediately = FolderReconciler.FindFilesNeedingUpload(
            new[] { file }, ledger, lastAttempt, maxBackoffSeconds: 900);
        Assert.Empty(immediately);

        var later = FolderReconciler.FindFilesNeedingUpload(
            new[] { file }, ledger, lastAttempt.AddMinutes(5), maxBackoffSeconds: 900);
        Assert.Equal(new[] { file.FullPath }, later);
    }

    [Fact]
    public void GetBackoff_IsExponential_AndCapped()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), FolderReconciler.GetBackoff(0, 900));
        Assert.Equal(TimeSpan.FromSeconds(2), FolderReconciler.GetBackoff(1, 900));
        Assert.Equal(TimeSpan.FromSeconds(8), FolderReconciler.GetBackoff(3, 900));
        Assert.Equal(TimeSpan.FromSeconds(30), FolderReconciler.GetBackoff(20, 30));
    }

    [Fact]
    public void CountPendingBacklog_CountsUnuploadedDiskFiles()
    {
        var ledgerPath = Path.Combine(_dir, "ledger.json");
        using var ledger = new FileLedger(ledgerPath, NullLogger<FileLedger>.Instance);
        ledger.Load();

        var uploaded = new DiscoveredFile(Path.Combine(_dir, "a.pdf"), 1, DateTime.UtcNow);
        var pending = new DiscoveredFile(Path.Combine(_dir, "b.pdf"), 2, DateTime.UtcNow);
        ledger.MarkUploaded(uploaded.FullPath, uploaded.Size, new DateTimeOffset(uploaded.LastWriteUtc, TimeSpan.Zero));

        Assert.Equal(1, FolderReconciler.CountPendingBacklog(new[] { uploaded, pending }, ledger));
    }
}
