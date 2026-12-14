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
            var result = FolderReconciler.Discover(_dir, includeSubdirectories: true);
            var names = result.Files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "also.pdf", "secret.pdf", "visible.pdf" }, names);
            return;
        }

        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            DiscoveryResult? result = null;
            var thrown = Record.Exception(() =>
                result = FolderReconciler.Discover(_dir, includeSubdirectories: true));
            Assert.Null(thrown);
            Assert.NotNull(result);

            var names = result.Value.Files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "also.pdf", "visible.pdf" }, names);
            Assert.DoesNotContain("secret.pdf", names);
            Assert.Contains(result.Value.SkippedFolders, p => string.Equals(
                Path.GetFullPath(p), Path.GetFullPath(locked), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.SetUnixFileMode(
                locked,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Discover_RecordsSkippedFolder_WhenListingThrowsUnauthorized()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        var open = Path.Combine(_dir, "open");
        Directory.CreateDirectory(open);
        File.WriteAllText(Path.Combine(open, "nested.tif"), "b");
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.pdf"), "x");

        var listing = new DenyFolderListing(locked);
        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);

        var names = result.Files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "keep.pdf", "nested.tif" }, names);
        Assert.DoesNotContain(result.Files, f => Path.GetFileName(f.FullPath) == "secret.pdf");
        Assert.Contains(result.SkippedFolders, p => string.Equals(
            Path.GetFullPath(p), Path.GetFullPath(locked), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Discover_RecordsSkippedFolder_WhenListingThrowsDirectoryNotFound()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        var vanished = Path.Combine(_dir, "vanished");
        Directory.CreateDirectory(vanished);

        var listing = new ThrowOnFolderListing(vanished, new DirectoryNotFoundException(vanished));
        var thrown = Record.Exception(() =>
        {
            var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);
            Assert.Contains(result.Files, f => Path.GetFileName(f.FullPath) == "keep.pdf");
            Assert.Contains(result.SkippedFolders, p => string.Equals(
                Path.GetFullPath(p), Path.GetFullPath(vanished), StringComparison.OrdinalIgnoreCase));
        });
        Assert.Null(thrown);
    }

    [Fact]
    public void Discover_FollowsDirectoryTaggedAsReparsePoint()
    {
        File.WriteAllText(Path.Combine(_dir, "root.pdf"), "a");
        var real = Path.Combine(_dir, "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "inside.pdf"), "x");

        var listing = new ForceReparseListing(real);
        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true, listing);

        var names = result.Files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "inside.pdf", "root.pdf" }, names);
        Assert.Contains(result.EnumeratedFolders, p => string.Equals(
            Path.GetFullPath(p), Path.GetFullPath(real), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Discover_IncludesFilesOlderThanNow_NoTimeCutoff()
    {
        var old = Path.Combine(_dir, "old.pdf");
        File.WriteAllText(old, "a");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-30));

        var result = FolderReconciler.Discover(_dir, includeSubdirectories: false);
        Assert.Contains(result.Files, f => string.Equals(
            Path.GetFullPath(f.FullPath), Path.GetFullPath(old), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Discover_TopDirectoryOnly_DoesNotEnterSubfolders()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "nested.tif"), "b");

        var result = FolderReconciler.Discover(_dir, includeSubdirectories: false);
        var names = result.Files.Select(f => Path.GetFileName(f.FullPath)).ToArray();
        Assert.Equal(new[] { "keep.pdf" }, names);
        Assert.Empty(result.SkippedFolders);
    }

    [Fact]
    public void Discover_SkipsTemporaryFiles_AndFindsRealOnes()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.pdf"), "a");
        File.WriteAllText(Path.Combine(_dir, "notes.tmp"), "tmp");
        File.WriteAllText(Path.Combine(_dir, "~$draft.docx"), "office");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "nested.tif"), "b");

        var result = FolderReconciler.Discover(_dir, includeSubdirectories: true);
        var names = result.Files.Select(f => Path.GetFileName(f.FullPath)).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "keep.pdf", "nested.tif" }, names);
        Assert.Empty(result.SkippedFolders);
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

    private sealed class ForceReparseListing : IDirectoryListing
    {
        private readonly string _reparse;
        private readonly IDirectoryListing _inner = FileSystemDirectoryListing.Instance;

        public ForceReparseListing(string reparse) => _reparse = Path.GetFullPath(reparse);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public IEnumerable<string> EnumerateFiles(string path) => _inner.EnumerateFiles(path);

        public IEnumerable<string> EnumerateDirectories(string path) => _inner.EnumerateDirectories(path);

        public FileAttributes GetAttributes(string path)
        {
            var attrs = _inner.GetAttributes(path);
            if (string.Equals(Path.GetFullPath(path), _reparse, StringComparison.OrdinalIgnoreCase))
                return attrs | FileAttributes.ReparsePoint;
            return attrs;
        }
    }
}
