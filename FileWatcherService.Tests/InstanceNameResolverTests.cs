using Microsoft.Extensions.Configuration;

namespace FileWatcherService.Tests;

public sealed class InstanceNameResolverTests
{
    [Fact]
    public void ConfiguredValue_WinsOverServiceName()
    {
        var name = InstanceNameResolver.Resolve("FileWatcherService", () => "LabScannerSharepointExport");
        Assert.Equal("FileWatcherService", name);
    }

    [Fact]
    public void WindowsServiceName_UsedWhenConfigEmpty()
    {
        var name = InstanceNameResolver.Resolve("  ", () => "LabScannerSharepointExport");
        Assert.Equal("LabScannerSharepointExport", name);
    }

    [Fact]
    public void DefaultsToDefault_WhenNothingConfigured()
    {
        Assert.Equal("default", InstanceNameResolver.Resolve(null, () => null));
        Assert.Equal("default", InstanceNameResolver.Resolve("", () => "  "));
        Assert.Equal(InstanceNameResolver.DefaultInstanceName, InstanceNameResolver.Resolve(null));
    }

    [Fact]
    public void TrimsConfiguredName()
    {
        Assert.Equal("FileWatcherService", InstanceNameResolver.Resolve("  FileWatcherService  ", () => "other"));
    }

    [Fact]
    public void DefaultLedgerPath_IsPerInstance()
    {
        var path = FileLedger.ResolveDefaultPath("LabScannerSharepointExport");
        Assert.Contains(Path.Combine("FileWatcherService", "LabScannerSharepointExport", "ledger.json"), path);
    }

    [Fact]
    public void SanitizeFolderName_ReplacesInvalidChars()
    {
        Assert.Equal("a_b", InstanceNameResolver.SanitizeFolderName("a/b"));
        Assert.Equal("default", InstanceNameResolver.SanitizeFolderName(" "));
    }
}

public sealed class SharePointSettingsTests
{
    [Fact]
    public void PrefersSharePointJsonKey()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SharePoint:ClientSecret"] = "from-json",
                ["ETCStorage.Commercial.ClientSecret"] = "from-legacy"
            })
            .Build();

        Assert.Equal("from-json", SharePointSettings.Get(config, "ClientSecret"));
    }

    [Fact]
    public void FallsBackToLegacyEtcStorageKey()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ETCStorage.Commercial.ClientSecret"] = "from-legacy"
            })
            .Build();

        Assert.Equal("from-legacy", SharePointSettings.Get(config, "ClientSecret"));
        Assert.Equal("ETCStorage.Commercial.ClientSecret", SharePointSettings.LegacyKey("ClientSecret"));
        Assert.Equal("ETCStorage.Commercial.TenantId", SharePointSettings.LegacyKey("TenantId"));
        Assert.Equal("ETCStorage.Commercial.FolderPath", SharePointSettings.LegacyKey("FolderPath"));
    }

    [Fact]
    public void FolderPath_PrefersSharePointJson_ThenLegacyKey()
    {
        var json = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SharePoint:FolderPath"] = "ETL",
                ["ETCStorage.Commercial.FolderPath"] = "legacy"
            })
            .Build();
        Assert.Equal("ETL", SharePointSettings.Get(json, "FolderPath"));

        var legacy = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ETCStorage.Commercial.FolderPath"] = "legacy"
            })
            .Build();
        Assert.Equal("legacy", SharePointSettings.Get(legacy, "FolderPath"));
    }
}
