namespace FileWatcherService.Tests;

public sealed class WatchPathTests
{
    [Theory]
    [InlineData(@"\\etlrom-dc1\lab\Scans")]
    [InlineData(@"\\etcrom-file2016\data\Scanned Documents")]
    [InlineData("//etlrom-dc1/lab/Scans")]
    [InlineData(@"\\?\UNC\etlrom-dc1\lab\Scans")]
    public void UncPaths_AreRemote_AndMustNotBeCreated(string path)
    {
        Assert.True(WatchPath.IsRemotePath(path));
        Assert.False(WatchPath.ShouldCreateIfMissing(path));
    }

    [Theory]
    [InlineData(@"C:\temp")]
    [InlineData(@"C:\FileWatcher")]
    [InlineData("/tmp/filewatcher")]
    public void LocalPaths_MayBeCreated(string path)
    {
        Assert.False(WatchPath.IsRemotePath(path));
        Assert.True(WatchPath.ShouldCreateIfMissing(path));
    }

    [Fact]
    public void EmptyPath_IsNotRemote()
    {
        Assert.False(WatchPath.IsRemotePath(null));
        Assert.False(WatchPath.IsRemotePath(""));
        Assert.False(WatchPath.IsRemotePath("   "));
    }
}

public sealed class NetworkPathErrorTests
{
    [Fact]
    public void NetworkPathNotFound_IsShareUnreachable()
    {
        var ex = NetworkPathError.NetworkPathNotFound();
        Assert.True(NetworkPathError.IsShareUnreachable(ex));
        Assert.False(NetworkPathError.IsAccessDenied(ex));
        Assert.Equal(NetworkPathError.ErrorBadNetPath, NetworkPathError.GetWin32Code(ex));
    }

    [Fact]
    public void NetworkNameDeleted_IsShareUnreachable()
    {
        var ex = NetworkPathError.NetworkNameDeleted();
        Assert.True(NetworkPathError.IsShareUnreachable(ex));
        Assert.Equal(NetworkPathError.ErrorNetNameDeleted, NetworkPathError.GetWin32Code(ex));
    }

    [Fact]
    public void AccessDenied_IsNotShareUnreachable()
    {
        var ex = new UnauthorizedAccessException("Access to the path is denied.");
        Assert.True(NetworkPathError.IsAccessDenied(ex));
        Assert.False(NetworkPathError.IsShareUnreachable(ex));
    }

    [Fact]
    public void InnerNetworkException_IsDetected()
    {
        var inner = NetworkPathError.NetworkNameDeleted();
        var outer = new IOException("watcher failed", inner);
        Assert.True(NetworkPathError.IsShareUnreachable(outer));
    }

    [Fact]
    public void MessageFallback_WithoutHResult()
    {
        var ex = new IOException("The specified network name is no longer available.");
        Assert.True(NetworkPathError.IsShareUnreachable(ex));
    }
}
