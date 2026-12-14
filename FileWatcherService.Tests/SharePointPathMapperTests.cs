namespace FileWatcherService.Tests;

public sealed class SharePointPathMapperTests
{
    [Fact]
    public void IncludesWatchFolderName_AndUsesForwardSlashes()
    {
        var watch = @"C:\ScannerOutput";
        var file = @"C:\ScannerOutput\Job1\page.tif";
        var path = SharePointPathMapper.GetSharePointPath(watch, file);
        Assert.Equal("ScannerOutput/Job1/page.tif", path);
    }

    [Fact]
    public void EmptyFolderPath_KeepsTodayBehavior()
    {
        var watch = @"\\etcrom-file2016\data\Scanned Documents";
        var file = @"\\etcrom-file2016\data\Scanned Documents\Inbox\page.tif";
        Assert.Equal(
            "Scanned Documents/Inbox/page.tif",
            SharePointPathMapper.GetSharePointPath(watch, file));
        Assert.Equal(
            "Scanned Documents/Inbox/page.tif",
            SharePointPathMapper.GetSharePointPath(watch, file, ""));
        Assert.Equal(
            "Scanned Documents/Inbox/page.tif",
            SharePointPathMapper.GetSharePointPath(watch, file, "  /  "));
    }

    [Fact]
    public void FolderPath_PrefixesLabScansPath()
    {
        var watch = @"\\etlrom-dc1\lab\Scans";
        var file = @"\\etlrom-dc1\lab\Scans\James_F\doc.pdf";
        var path = SharePointPathMapper.GetSharePointPath(watch, file, "ETL");
        Assert.Equal("ETL/Scans/James_F/doc.pdf", path);
    }

    [Fact]
    public void FolderPath_TrimsSlashesAndBackslashes()
    {
        var watch = @"\\etlrom-dc1\lab\Scans";
        var file = @"\\etlrom-dc1\lab\Scans\James_F\doc.pdf";
        Assert.Equal(
            "ETL/Scans/James_F/doc.pdf",
            SharePointPathMapper.GetSharePointPath(watch, file, @"\ETL/"));
        Assert.Equal(
            "ETL/Scans/James_F/doc.pdf",
            SharePointPathMapper.GetSharePointPath(watch, file, " /ETL\\ "));
    }

    [Fact]
    public void NormalizeFolderPath_ReturnsNullWhenEmpty()
    {
        Assert.Null(SharePointPathMapper.NormalizeFolderPath(null));
        Assert.Null(SharePointPathMapper.NormalizeFolderPath(""));
        Assert.Null(SharePointPathMapper.NormalizeFolderPath("  //  "));
        Assert.Equal("ETL", SharePointPathMapper.NormalizeFolderPath("/ETL/"));
    }
}
