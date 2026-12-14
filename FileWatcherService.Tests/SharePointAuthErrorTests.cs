namespace FileWatcherService.Tests;

public sealed class SharePointAuthErrorTests
{
    [Fact]
    public void ClassifiesExpiredClientSecret()
    {
        const string body =
            "AADSTS7000222: The provided client secret keys for app '5452355e-9f18-40a5-9214-0eb97564cec1' are expired.";

        Assert.True(SharePointAuthError.TryClassify(body, out var code, out var expired));
        Assert.Equal("AADSTS7000222", code);
        Assert.True(expired);
    }

    [Fact]
    public void ClassifiesInvalidSecret()
    {
        const string body = "AADSTS7000215: Invalid client secret provided. invalid_client";
        Assert.True(SharePointAuthError.TryClassify(body, out var code, out var expired));
        Assert.Equal("AADSTS7000215", code);
        Assert.False(expired);
    }

    [Fact]
    public void WalksInnerExceptions()
    {
        var inner = new InvalidOperationException("AADSTS7000222: The provided client secret keys are expired.");
        var outer = new Exception("upload failed", inner);

        Assert.True(SharePointAuthError.IsAuthFailure(outer, out var code, out var expired));
        Assert.Equal("AADSTS7000222", code);
        Assert.True(expired);
    }

    [Fact]
    public void NonAuthErrors_AreNotClassified()
    {
        Assert.False(SharePointAuthError.TryClassify("disk full", out var code, out var expired));
        Assert.Null(code);
        Assert.False(expired);
    }
}
