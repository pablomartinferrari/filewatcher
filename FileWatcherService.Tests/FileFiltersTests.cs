namespace FileWatcherService.Tests;

public sealed class FileFiltersTests
{
    [Theory]
    [InlineData(@"C:\scans\job.pdf", false)]
    [InlineData(@"C:\scans\notes.tmp", true)]
    [InlineData(@"C:\scans\~$invoice.xlsx", true)]
    [InlineData(@"C:\scans\Thumbs.db", true)]
    [InlineData(@"C:\scans\desktop.ini", true)]
    [InlineData(@"C:\scans\file.crdownload", true)]
    [InlineData(@"C:\scans\ledger.json", true)]
    [InlineData(@"C:\scans\photo.tif", false)]
    public void IsTemporaryFile(string path, bool expected)
    {
        Assert.Equal(expected, FileFilters.IsTemporaryFile(path));
        Assert.Equal(!expected, FileFilters.ShouldWatch(path));
    }
}
