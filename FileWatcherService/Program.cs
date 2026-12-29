using FileWatcherService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);

builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "File Watcher Service";
});
builder.Services.Configure<HostOptions>(options =>
{
    options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
});

builder.Services.Configure<FileWatcherOptions>(builder.Configuration.GetSection(FileWatcherOptions.SectionName));

var instanceName = InstanceNameResolver.Resolve(
    builder.Configuration["FileWatcher:InstanceName"],
    InstanceNameResolver.TryGetWindowsServiceName);
builder.Services.AddSingleton(new FileWatcherInstance(instanceName));
builder.Services.PostConfigure<FileWatcherOptions>(options =>
{
    if (string.IsNullOrWhiteSpace(options.InstanceName))
        options.InstanceName = instanceName;
    if (string.IsNullOrWhiteSpace(options.SharePointFolderPath))
        options.SharePointFolderPath = SharePointSettings.Get(builder.Configuration, "FolderPath");
});
Console.WriteLine($"File watcher instance: {instanceName}");
builder.AddFileWatcherTelemetry(instanceName);

builder.Services.AddHttpClient("SharePointGraph", client =>
{
    client.Timeout = TimeSpan.FromMinutes(2);
});
builder.Services.AddSingleton<GraphSharePointClient>(sp =>
{
    var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("SharePointGraph");
    return new GraphSharePointClient(
        http,
        sp.GetRequiredService<ILogger<GraphSharePointClient>>(),
        sp.GetRequiredService<IConfiguration>());
});

builder.Services.AddSingleton<FileLedger>(sp =>
{
    var options = sp.GetRequiredService<IOptions<FileWatcherOptions>>().Value;
    var logger = sp.GetRequiredService<ILogger<FileLedger>>();
    var path = string.IsNullOrWhiteSpace(options.LedgerPath)
        ? FileLedger.ResolveDefaultPath(options.InstanceName)
        : options.LedgerPath;
    var ledger = new FileLedger(path, logger);
    ledger.Load();
    sp.GetRequiredService<TelemetryState>().HydrateFromLedger(ledger);
    return ledger;
});

var uploaderType = builder.Configuration.GetValue<string>("SharePoint:UploaderType") ?? "DirectAPI";
if (uploaderType.Equals("ETCStorageHelper", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ISharePointUploader, ETCStorageHelperUploadService>();
    Console.WriteLine("Using ETCStorageHelper uploader");
}
else
{
    builder.Services.AddSingleton<ISharePointUploader, SharePointUploadService>();
    Console.WriteLine("Using Direct API uploader");
}

builder.Services.AddSingleton<UploadCoordinator>();
builder.Services.AddSingleton<CatchUpSignal>();
builder.Services.AddSingleton<FatalProcessExit>();
builder.Services.AddSingleton<WatchPathHealth>();
builder.Services.AddSingleton<IWatchPathProbe, FileSystemWatchPathProbe>();
builder.Services.AddSingleton<IPathWatcherFactory, FileSystemPathWatcherFactory>();
builder.Services.AddSingleton<IDirectoryListing>(_ => FileSystemDirectoryListing.Instance);
builder.Services.AddSingleton<WatchPathSupervisor>();
builder.Services.AddHostedService<FileWatcher>();
builder.Services.AddHostedService<ReconciliationService>();
builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddHostedService<SharePointHealthCheckService>();

var host = builder.Build();
var fatal = host.Services.GetRequiredService<FatalProcessExit>();
try
{
    host.Run();
}
catch (Exception)
{
    fatal.MarkFailed(host.Services.GetService<IHostLifetime>());
    throw;
}
finally
{
    fatal.ApplyProcessExitCode();
}
