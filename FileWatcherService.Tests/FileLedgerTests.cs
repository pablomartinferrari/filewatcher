using Microsoft.Extensions.Logging.Abstractions;

namespace FileWatcherService.Tests;

public sealed class FileLedgerTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public FileLedgerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FileWatcherLedgerTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "ledger.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void MarksUploaded_AndSurvivesRestart()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        var writeTime = DateTimeOffset.UtcNow;

        using (var ledger = new FileLedger(_path, NullLogger<FileLedger>.Instance))
        {
            ledger.Load();
            ledger.MarkSeen(file, 100, writeTime, "temp/scan.pdf");
            ledger.MarkUploaded(file, 100, writeTime, "temp/scan.pdf");

            Assert.Equal(FileLedgerStatus.Uploaded, ledger.Get(file)!.Status);
            Assert.Equal(file, ledger.LastSuccessfulFile);
            Assert.True(ledger.IsUploadedAndUnchanged(file, 100, writeTime));
            Assert.Equal(0, ledger.CountBacklog());
        }

        using var reloaded = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        reloaded.Load();

        Assert.Equal(FileLedgerStatus.Uploaded, reloaded.Get(file)!.Status);
        Assert.Equal(file, reloaded.LastSuccessfulFile);
        Assert.NotNull(reloaded.LastSuccessfulUploadUtc);
        Assert.True(reloaded.IsUploadedAndUnchanged(file, 100, writeTime));
        Assert.Equal("temp/scan.pdf", reloaded.Get(file)!.SharePointPath);
    }

    [Fact]
    public void FailedStatus_SurvivesRestart_WithError()
    {
        var file = Path.Combine(_dir, "bad.pdf");

        using (var ledger = new FileLedger(_path, NullLogger<FileLedger>.Instance))
        {
            ledger.Load();
            ledger.MarkSeen(file, 10, DateTimeOffset.UtcNow);
            ledger.MarkInProgress(file);
            ledger.MarkFailed(file, "AADSTS7000222 expired secret", "AADSTS7000222");
        }

        using var reloaded = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        reloaded.Load();
        var entry = reloaded.Get(file);
        Assert.NotNull(entry);
        Assert.Equal(FileLedgerStatus.Failed, entry!.Status);
        Assert.Equal("AADSTS7000222", entry.LastErrorCode);
        Assert.Contains("AADSTS7000222", entry.LastError);
        Assert.Equal(1, reloaded.CountBacklog());
    }

    [Fact]
    public void ChangedFile_IsNoLongerConsideredUploaded()
    {
        var file = Path.Combine(_dir, "scan.pdf");
        var writeTime = DateTimeOffset.UtcNow;

        using var ledger = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        ledger.Load();
        ledger.MarkUploaded(file, 100, writeTime);
        Assert.True(ledger.IsUploadedAndUnchanged(file, 100, writeTime));

        ledger.MarkSeen(file, 200, writeTime.AddMinutes(1));
        Assert.Equal(FileLedgerStatus.Pending, ledger.Get(file)!.Status);
        Assert.False(ledger.IsUploadedAndUnchanged(file, 200, writeTime.AddMinutes(1)));
        Assert.Equal(1, ledger.CountBacklog());
    }

    [Fact]
    public void BulkUpdate_FlushesOnce()
    {
        using var ledger = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        ledger.Load();
        using (ledger.BeginBulkUpdate())
        {
            for (var i = 0; i < 25; i++)
            {
                var file = Path.Combine(_dir, $"f{i}.pdf");
                ledger.MarkSeen(file, i, DateTimeOffset.UtcNow);
            }
        }

        Assert.True(File.Exists(_path));
        using var reloaded = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        reloaded.Load();
        Assert.Equal(25, reloaded.GetAll().Count);
    }

    [Fact]
    public void Flush_DoesNotThrow_WhenLedgerFileIsLocked()
    {
        using var ledger = new FileLedger(_path, NullLogger<FileLedger>.Instance);
        ledger.Load();
        ledger.MarkSeen(Path.Combine(_dir, "a.pdf"), 1, DateTimeOffset.UtcNow);
        Assert.True(File.Exists(_path));

        using var lockStream = new FileStream(
            _path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var thrown = Record.Exception(() =>
        {
            ledger.MarkSeen(Path.Combine(_dir, "b.pdf"), 2, DateTimeOffset.UtcNow);
            ledger.Flush();
        });
        Assert.Null(thrown);
        Assert.NotNull(ledger.Get(Path.Combine(_dir, "b.pdf")));
    }
}
