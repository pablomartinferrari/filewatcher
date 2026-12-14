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
}
